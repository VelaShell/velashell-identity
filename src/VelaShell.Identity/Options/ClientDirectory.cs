using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace VelaShell.Identity.Options;

/// <summary>页面上展示的一个客户端(应用)。</summary>
/// <param name="ClientId">客户端标识。</param>
/// <param name="DisplayName">展示名。</param>
/// <param name="HomeUrl">应用首页,没有可用地址时为空。</param>
/// <param name="Host">应用的主机名(含端口),给用户核对"要跳去的是不是那个站"。</param>
public sealed record ClientInfo(string ClientId, string DisplayName, string? HomeUrl, string? Host);

/// <summary>
/// 把配置里的客户端翻译成页面能用的信息:登录页上的"继续前往 xxx"、账户中心里的应用列表。
///
/// 只读配置,不查 OpenIddict 的库 —— 客户端本来就是每次启动按配置覆盖进库的,两边一致。
/// </summary>
public sealed class ClientDirectory(IOptions<IdentityServerOptions> options)
{
    /// <summary>全部已登记的客户端。</summary>
    public IReadOnlyList<ClientInfo> All { get; } = [.. options.Value.Clients
                                                             .Where(static c => !string.IsNullOrWhiteSpace(c.ClientId))
                                                             .Select(static c => ToInfo(c, null))];

    /// <summary>
    /// 从登录页的 ReturnUrl(一次被打断的授权请求)里认出是哪个应用在请求登录。
    ///
    /// 只有 <c>client_id</c> 是已登记的客户端、且 <c>redirect_uri</c> 恰好在它的回跳白名单里时才认 ——
    /// 页面上那句"继续前往 某某(域名)"是给用户防钓鱼用的,宁可不显示,也不能显示一个没核实过的名字或域名。
    /// </summary>
    public ClientInfo? FromReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrEmpty(returnUrl) || !returnUrl.StartsWith("/connect/authorize", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        int question = returnUrl.IndexOf('?', StringComparison.Ordinal);
        if (question < 0)
        {
            return null;
        }

        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query = QueryHelpers.ParseQuery(returnUrl[question..]);
        string? clientId = query.TryGetValue("client_id", out var id) ? id.ToString() : null;
        string? redirectUri = query.TryGetValue("redirect_uri", out var uri) ? uri.ToString() : null;

        ClientOptions? client = options.Value.Clients.FirstOrDefault(c => string.Equals(c.ClientId, clientId, StringComparison.Ordinal));
        if (client is null || redirectUri is null || !client.RedirectUris.Contains(redirectUri, StringComparer.Ordinal))
        {
            return null;
        }
        return ToInfo(client, redirectUri);
    }

    private static ClientInfo ToInfo(ClientOptions client, string? redirectUri)
    {
        // 首页优先取退出后的回跳地址(它通常就是应用首页),其次取回跳地址的站点根。
        string? home = client.PostLogoutRedirectUris.FirstOrDefault(static u => Uri.TryCreate(u, UriKind.Absolute, out _))
                       ?? Origin(client.RedirectUris.FirstOrDefault());
        Uri? hostSource = Uri.TryCreate(redirectUri ?? home, UriKind.Absolute, out Uri? parsed) ? parsed : null;
        string name = string.IsNullOrWhiteSpace(client.DisplayName) ? client.ClientId : client.DisplayName;
        return new(client.ClientId, name, home, hostSource?.Authority);
    }

    private static string? Origin(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) ? parsed.GetLeftPart(UriPartial.Authority) + "/" : null;
}
