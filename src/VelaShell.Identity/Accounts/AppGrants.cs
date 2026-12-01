using OpenIddict.Abstractions;
using VelaShell.Identity.Options;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace VelaShell.Identity.Accounts;

/// <summary>一个已经用本账号登录过、手上还握着有效授权的应用。</summary>
/// <param name="Client">应用信息。</param>
/// <param name="AuthorizedAt">最近一次授权的时间,查不到为空。</param>
public sealed record ConnectedApp(ClientInfo Client, DateTimeOffset? AuthorizedAt);

/// <summary>
/// 账号中心里「已接入的应用」:列出某个账号授权过哪些应用,以及把某个应用移除。
///
/// "移除"吊销的是**这个账号**对**这个应用**的授权与令牌,应用本身的注册不动 ——
/// 客户端仍然只由配置管理(见 <see cref="Seeding.OpenIddictSeeder" />)。
/// 吊销之后应用换不出新令牌,下一次续期就会要求重新登录;
/// 但已签出去的访问令牌是下游自行验签的 JWT,切不掉,只能等它过期。
///
/// 遍历的是配置里的那几个客户端,而不是按 sub 扫令牌集合:
/// 令牌与授权的索引都以应用 ID 打头,按"应用 + sub"查才走得上索引。
/// </summary>
public sealed class AppGrants(
    ClientDirectory clients,
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens)
{
    /// <summary>列出账号授权过的应用。</summary>
    public async Task<IReadOnlyList<ConnectedApp>> ListAsync(string subject, CancellationToken cancel = default)
    {
        List<ConnectedApp> connected = [];
        foreach (ClientInfo client in clients.All)
        {
            if (await ApplicationIdAsync(client.ClientId, cancel) is not { } appId)
            {
                continue;
            }

            bool found = false;
            DateTimeOffset? latest = null;
            await foreach (object authorization in authorizations.FindAsync((subject, appId, Statuses.Valid, null, null), cancel))
            {
                found = true;
                DateTimeOffset? created = await authorizations.GetCreationDateAsync(authorization, cancel);
                if (created > latest || latest is null)
                {
                    latest = created;
                }
            }

            // 兜底:没有授权记录、只有令牌的情况(比如关掉过授权存储的历史部署)。找到一张没过期的就够了。
            if (!found)
            {
                await foreach (object token in tokens.FindAsync((subject, appId, Statuses.Valid, null), cancel))
                {
                    if (await tokens.GetExpirationDateAsync(token, cancel) is { } expires && expires <= DateTimeOffset.UtcNow)
                    {
                        continue;
                    }
                    found = true;
                    latest = await tokens.GetCreationDateAsync(token, cancel);
                    break;
                }
            }

            if (found)
            {
                connected.Add(new(client, latest));
            }
        }
        return connected;
    }

    /// <summary>吊销账号对某个应用的全部授权与令牌。</summary>
    /// <returns>应用是否存在。</returns>
    public async Task<bool> RevokeAsync(string subject, string clientId, CancellationToken cancel = default)
    {
        if (!clients.All.Any(c => c.ClientId == clientId) || await ApplicationIdAsync(clientId, cancel) is not { } appId)
        {
            return false;
        }
        await authorizations.RevokeAsync(subject, appId, null, null, cancel);
        await tokens.RevokeAsync(subject, appId, null, null, cancel);
        return true;
    }

    private async Task<string?> ApplicationIdAsync(string clientId, CancellationToken cancel) =>
        await applications.FindByClientIdAsync(clientId, cancel) is { } application
            ? await applications.GetIdAsync(application, cancel)
            : null;
}
