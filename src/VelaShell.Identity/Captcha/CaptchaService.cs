using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using VelaShell.Identity.Options;

namespace VelaShell.Identity.Captcha;

/// <summary>兑换的结论。<see cref="Reason" /> 是给验证组件看的机器码,<see cref="Error" /> 是给人看的话。</summary>
public sealed record CaptchaRedeemResult(bool Success, string? Token = null, long? Expires = null, string? Reason = null, string? Error = null);

/// <summary>
/// 人机验证的服务端:签发质询、兑换解、核销表单里的令牌。
///
/// 对验证组件(cap-widget 0.1.64)说的是 Cap 的 format 2 协议,内容与 capjs-core 0.1.20 一致:
/// <list type="bullet">
/// <item><c>POST /cap/challenge</c> → <c>{ token, format: 2, challenges: [{ protocol: "hashwx", payload: { c, d, n } }], expires }</c></item>
/// <item><c>POST /cap/redeem</c> ← <c>{ token, solutions: [{ nonce }] }</c> → <c>{ success, token, expires }</c></item>
/// <item>表单里的隐藏字段 <c>cap-token</c> = <c>id:secret</c>,提交时核销</item>
/// </list>
///
/// 与 capjs-core 不同的只有<b>质询令牌的内部格式</b>:它对验证组件是不透明的,所以这里不复刻那套
/// 手写的 JWT + AES-GCM,而是交给 DataProtection(带到期时间的认证加密)——
/// 少一份要自己保管的密钥,也少一处自己写的密码学。
///
/// 浏览器编译不了 WebAssembly 时(Safari 锁定模式等)验证组件会带 <c>?wasm=0</c>,
/// 这时改发 sha256-pow:组件有纯 JS 的求解器,慢一些,但人还能登录。
/// </summary>
public sealed partial class CaptchaService(
    HashWx hashwx,
    CaptchaStore store,
    IDataProtectionProvider protection,
    IOptionsMonitor<CaptchaOptions> options)
{
    /// <summary>表单里令牌字段的名字(验证组件的默认值)。</summary>
    public const string FormField = "cap-token";

    /// <summary>表单核销失败时给用户的话。三张表单共用,也就不会因措辞不同而泄露任何账号信息。</summary>
    public const string FailedMessage = "人机验证没有通过或已过期,请重新验证后再提交。";

    /// <summary>一道质询的有效期(与 capjs-core 默认值一致)。</summary>
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(10);

    /// <summary>兑换出的令牌的有效期(与 capjs-core 默认值一致)。验证组件会在到期时自动重做。</summary>
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(20);

    /// <summary>把总难度拆成几道子质询。越多,求解耗时越平稳(与 capjs-core 默认值一致)。</summary>
    private const int HashWxChallengeCount = 4;

    /// <summary>sha256-pow 每道题要求哈希的十六进制前缀有几个 0(与 capjs-core 默认值一致)。</summary>
    private const int Sha256Zeros = 4;

    private readonly ITimeLimitedDataProtector _protector =
        protection.CreateProtector("VelaShell.Identity.Captcha.Challenge.v1").ToTimeLimitedDataProtector();

    /// <summary>当前是否要求人机验证。</summary>
    public bool Active => options.CurrentValue.Active;

    /// <summary>签发一道质询。</summary>
    public object CreateChallenge(bool wasm)
    {
        int difficulty = Math.Clamp(options.CurrentValue.Difficulty, 1, HashWx.MaxDifficulty);
        DateTimeOffset expires = DateTimeOffset.UtcNow + ChallengeLifetime;

        List<ExpectedSolution> expected = [];
        List<object> challenges = [];
        if (wasm)
        {
            int each = Math.Max(1, (int)Math.Round(difficulty / (double)HashWxChallengeCount));
            for (int i = 0; i < HashWxChallengeCount; i++)
            {
                string c = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(HashWx.ChallengeSize));
                expected.Add(new("hashwx", c, each, HashWx.NoncesPerHash));
                challenges.Add(new { protocol = "hashwx", payload = new { c, d = each, n = HashWx.NoncesPerHash } });
            }
        }
        else
        {
            // 按"期望哈希次数"折算成同等量的 sha256 题:每道期望 16^4 = 65536 次。
            int count = Math.Clamp((int)Math.Ceiling(difficulty / 65536.0), 1, 1000);
            string target = new('0', Sha256Zeros);
            for (int i = 0; i < count; i++)
            {
                string salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                expected.Add(new("sha256-pow", salt, 0, 0, target));
                challenges.Add(new { protocol = "sha256-pow", payload = new { salt, target } });
            }
        }

        ChallengeState state = new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), expires.ToUnixTimeMilliseconds(), expected);
        string token = _protector.Protect(JsonSerializer.Serialize(state), expires);
        return new { token, format = 2, challenges, expires = state.Expires };
    }

    /// <summary>
    /// 兑换:逐道核对解,核对通过后认领这道质询(只能认领一次),再发一张一次性令牌。
    /// 先核对、后认领 —— 与 capjs-core 同一个顺序:乱填的解消耗不掉正常访客的质询。
    /// </summary>
    public async Task<CaptchaRedeemResult> RedeemAsync(JsonElement body, CancellationToken cancel = default)
    {
        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("token", out JsonElement tokenElement) || tokenElement.ValueKind != JsonValueKind.String)
        {
            return Fail("missing_token");
        }
        if (!body.TryGetProperty("solutions", out JsonElement solutions) || solutions.ValueKind != JsonValueKind.Array)
        {
            return Fail("missing_solutions");
        }

        ChallengeState? state;
        try
        {
            state = JsonSerializer.Deserialize<ChallengeState>(_protector.Unprotect(tokenElement.GetString()!));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            // 篡改过的、别的部署签的、过期的,DataProtection 一律抛 CryptographicException。
            return Fail("invalid_token");
        }
        if (state?.Expected is not { Count: > 0 } expected || solutions.GetArrayLength() != expected.Count)
        {
            return Fail("invalid_solutions");
        }

        int index = 0;
        foreach (JsonElement solution in solutions.EnumerateArray())
        {
            if (!Check(expected[index++], solution))
            {
                return Fail("invalid_solution");
            }
        }

        DateTime challengeExpires = DateTimeOffset.FromUnixTimeMilliseconds(state.Expires).UtcDateTime;
        if (!await store.ClaimChallengeAsync(state.Id, challengeExpires, cancel))
        {
            return Fail("already_redeemed");
        }

        string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        string secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(15));
        DateTimeOffset tokenExpires = DateTimeOffset.UtcNow + TokenLifetime;
        await store.SaveTokenAsync(KeyOf(id, secret), tokenExpires.UtcDateTime, cancel);
        return new(true, $"{id}:{secret}", tokenExpires.ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// 核销表单提交上来的令牌。没开人机验证时恒为 true。
    /// 一张令牌只放行一次 —— 每次登录尝试都要重新付一遍算力,这正是它的意义。
    /// </summary>
    public async Task<bool> VerifyAsync(string? token, CancellationToken cancel = default)
    {
        if (!Active)
        {
            return true;
        }
        int colon = token?.IndexOf(':') ?? -1;
        if (colon <= 0 || colon == token!.Length - 1 || token.Length > 128)
        {
            return false;
        }
        return await store.ConsumeTokenAsync(KeyOf(token[..colon], token[(colon + 1)..]), cancel);
    }

    /// <summary>库里只存 <c>id:sha256(secret)</c>:库被读走也拿不出能用的令牌。</summary>
    private static string KeyOf(string id, string secret) =>
        $"{id}:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)))}";

    private bool Check(ExpectedSolution e, JsonElement solution)
    {
        if (solution.ValueKind != JsonValueKind.Object || !solution.TryGetProperty("nonce", out JsonElement nonce))
        {
            return false;
        }
        // 数字要原样当字符串用:sha256-pow 的输入是 salt 与 nonce 的字符串拼接,与浏览器端 `salt + nonce` 一致。
        string? text = nonce.ValueKind switch
        {
            JsonValueKind.String => nonce.GetString(),
            JsonValueKind.Number => nonce.GetRawText(),
            _ => null
        };
        if (text is null || !Digits().IsMatch(text))
        {
            return false;
        }

        if (e.Protocol == "hashwx")
        {
            return ulong.TryParse(text, out ulong value) && e.N is > 0 and <= 1_048_576
                   && Convert.FromHexString(e.C) is { Length: HashWx.ChallengeSize } challenge
                   && hashwx.Verify(challenge, e.D, e.N, value);
        }
        if (e.Protocol == "sha256-pow" && e.Target is { } target)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(e.C + text));
            return Convert.ToHexStringLower(hash).StartsWith(target, StringComparison.Ordinal);
        }
        return false;
    }

    private static CaptchaRedeemResult Fail(string reason) =>
        new(false, Reason: reason, Error: reason switch
        {
            "already_redeemed" => "这道验证已经用过了,请刷新页面重试。",
            "invalid_token" => "验证已过期,请刷新页面重试。",
            _ => "验证没有通过,请重试。"
        });

    /// <summary>nonce 只能是 1~20 位十进制数字(u64 的范围)。</summary>
    [GeneratedRegex("^[0-9]{1,20}$")]
    private static partial Regex Digits();

    /// <summary>质询令牌里加密保存的内容。</summary>
    private sealed record ChallengeState(string Id, long Expires, List<ExpectedSolution> Expected);

    /// <summary>
    /// 一道子质询的正确答案要满足什么。hashwx:<c>C</c> 是质询、<c>D</c> 难度、<c>N</c> 每个哈希函数覆盖的 nonce 数;
    /// sha256-pow:<c>C</c> 是 salt、<c>Target</c> 是要求的前缀。
    /// </summary>
    private sealed record ExpectedSolution(string Protocol, string C, int D, int N, string? Target = null);
}
