using System.Security.Claims;
using Microsoft.Extensions.Options;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace VelaShell.Identity.Options;

/// <summary>判断某个 <c>sub</c> 是不是认证服务自己的管理员。只看配置,见 <see cref="AdminOptions" />。</summary>
public sealed class AdminDirectory(IOptionsMonitor<AdminOptions> options)
{
    /// <summary>名单里有没有这个 sub。</summary>
    public bool IsAdmin(string? subject) =>
        !string.IsNullOrWhiteSpace(subject)
        && options.CurrentValue.Subjects.Any(s => string.Equals(s?.Trim(), subject, StringComparison.Ordinal));

    /// <summary>当前登录的人是不是管理员。会话 cookie 的安全戳与停用状态已由 OnValidatePrincipal 每次核过。</summary>
    public bool IsAdmin(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && IsAdmin(user.FindFirst(Claims.Subject)?.Value);

    /// <summary>名单是否为空(一个管理员都没配)。</summary>
    public bool IsEmpty => !options.CurrentValue.Subjects.Any(static s => !string.IsNullOrWhiteSpace(s));
}
