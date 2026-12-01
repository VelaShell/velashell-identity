using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using VelaShell.Identity.Accounts;
using VelaShell.Identity.Options;
using VelaShell.Identity.Pages.Account;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace VelaShell.Identity.Pages;

/// <summary>
/// 认证服务的门面页:没登录时给两个入口,登录后给"我是谁"和改口令。
/// 这里刻意把 <c>sub</c> 显示出来 —— 市场的审核员名单要用它,不然只能去数据库里翻。
/// </summary>
// 头像走 multipart 上传。上限给到 2 MB(AvatarStore 自己卡 1 MB):超出 Kestrel 这一层的直接 413,
// 不必先把一个几十 MB 的请求体读完再说"太大了"。页面上其它表单都只有几百字节,不受影响。
[RequestSizeLimit(2 * 1024 * 1024)]
[RequestFormLimits(MultipartBodyLengthLimit = 2 * 1024 * 1024)]
public sealed class IndexModel(AccountStore accounts, IOptionsMonitor<AccountOptions> options,
                               IOptions<IdentityServerOptions> server, ClientDirectory clients,
                               AvatarStore avatars, AppGrants grants, AdminDirectory admins) : PageModel
{
    /// <summary>全部已登记的应用。未登录时的入口条、顶栏的"返回"用它。</summary>
    public IReadOnlyList<ClientInfo> Apps => clients.All;

    /// <summary>当前账号真正授权过、可以移除的应用。只在渲染已登录页面时加载。</summary>
    public IReadOnlyList<ConnectedApp> ConnectedApps { get; private set; } = [];

    /// <summary>还没用这个账号登录过、但有首页可去的应用。</summary>
    public IEnumerable<ClientInfo> OtherApps =>
        Apps.Where(a => a.HomeUrl is not null && ConnectedApps.All(c => c.Client.ClientId != a.ClientId));

    /// <summary>当前账号是不是认证服务的管理员(决定显不显示「管理后台」入口)。</summary>
    public bool IsAdmin => admins.IsAdmin(User);

    /// <summary>头像上传的失败原因。</summary>
    public string? AvatarError { get; private set; }

    /// <summary>头像操作的结果提示。</summary>
    public string? AvatarMessage { get; private set; }

    /// <summary>移除应用的结果提示。</summary>
    public string? AppsMessage { get; private set; }

    /// <summary>头像上传的上限,提示语里要用。</summary>
    public int AvatarMaxKilobytes => AvatarStore.MaxBytes / 1024;

    /// <summary>头像文件。</summary>
    [BindProperty]
    public IFormFile? AvatarFile { get; set; }

    /// <summary>口令最小长度,占位提示里要用。</summary>
    public int MinimumPasswordLength => options.CurrentValue.MinimumPasswordLength;

    /// <summary>当前登录的账号,未登录为 <c>null</c>。</summary>
    public IdentityAccount? Account { get; private set; }

    /// <summary>
    /// 访问令牌寿命。改口令的提示语里要用它 —— 换戳能立刻切断会话与刷新令牌,
    /// 但**已经签出去的访问令牌切不掉**,只能等它自己过期。写死一个数字迟早会与配置对不上。
    /// </summary>
    public TimeSpan AccessTokenLifetime => server.Value.AccessTokenLifetime;

    /// <summary>改口令的失败原因。</summary>
    public string? Error { get; private set; }

    /// <summary>改口令是否刚刚成功。</summary>
    public bool PasswordChanged { get; private set; }

    /// <summary>改资料的失败原因。与改口令分开:两个表单在同一页上,错误不该串台。</summary>
    public string? ProfileError { get; private set; }

    /// <summary>资料是否刚刚保存成功。</summary>
    public bool ProfileSaved { get; private set; }

    /// <summary>是否开放自助注册。</summary>
    public bool AllowRegistration => options.CurrentValue.AllowSelfRegistration;

    /// <summary>当前口令(仅用于改口令表单)。</summary>
    [BindProperty]
    public string CurrentPassword { get; set; } = "";

    /// <summary>新口令。</summary>
    [BindProperty]
    public string NewPassword { get; set; } = "";

    /// <summary>资料表单:邮箱。</summary>
    [BindProperty]
    public string ProfileEmail { get; set; } = "";

    /// <summary>资料表单:显示名。</summary>
    [BindProperty]
    public string? ProfileDisplayName { get; set; }

    /// <summary>渲染页面。</summary>
    public async Task OnGetAsync(CancellationToken cancel)
    {
        await LoadAsync(cancel);
        FillProfileForm();
    }

    /// <summary>
    /// 改资料(显示名 + 邮箱)。不要旧口令 —— 这不是凭据变更,
    /// 而且能走到这里的人已经握着一张有效会话了。
    /// </summary>
    public async Task<IActionResult> OnPostProfileAsync(CancellationToken cancel)
    {
        await LoadAsync(cancel);
        if (Account is null)
        {
            return RedirectToPage("/Account/Login");
        }

        RegistrationResult result = await accounts.UpdateProfileAsync(Account, ProfileEmail, ProfileDisplayName, cancel);
        if (!result.Succeeded)
        {
            ProfileError = result.Error;
            return Page();
        }

        // 会话 cookie 里带着 name 声明,显示名改了就得重签,否则页面顶上还挂着旧名字。
        // 这里不换安全戳,所以别的设备**不会**被踢下线 —— 改昵称不该有那种后果。
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            SessionPrincipal.Create(Account),
            new AuthenticationProperties { IsPersistent = true, IssuedUtc = DateTimeOffset.UtcNow });
        ProfileSaved = true;
        FillProfileForm();
        return Page();
    }

    /// <summary>改口令。旧口令必须对得上,否则一张被顺走的 cookie 就能顶掉账号。</summary>
    public async Task<IActionResult> OnPostPasswordAsync(CancellationToken cancel)
    {
        await LoadAsync(cancel);
        FillProfileForm();
        if (Account is null)
        {
            return RedirectToPage("/Account/Login");
        }

        if (await accounts.CheckPasswordAsync(Account, CurrentPassword, cancel) != SignInStatus.Success)
        {
            Error = "当前口令不对。";
            return Page();
        }
        if (NewPassword.Length < options.CurrentValue.MinimumPasswordLength)
        {
            Error = $"新口令至少 {options.CurrentValue.MinimumPasswordLength} 位。";
            return Page();
        }

        await accounts.ChangePasswordAsync(Account, NewPassword, cancel);
        // 换戳会让所有带旧戳的 cookie 立刻失效 —— 包括当前这一张。用新戳重签一次,
        // 否则"改完口令,下一次点击就被弹回登录页"的是本人,而不是那个该被踢掉的人。
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            SessionPrincipal.Create(Account),
            new AuthenticationProperties { IsPersistent = true, IssuedUtc = DateTimeOffset.UtcNow });
        PasswordChanged = true;
        return Page();
    }

    /// <summary>
    /// 换头像。不重签 cookie:会话里不带头像,页面每次都从账号现取。
    /// 下游令牌里的 <c>picture</c> 要等下一次续期才换成新地址。
    /// </summary>
    public async Task<IActionResult> OnPostAvatarAsync(CancellationToken cancel)
    {
        await LoadAsync(cancel);
        FillProfileForm();
        if (Account is null)
        {
            return RedirectToPage("/Account/Login");
        }

        AvatarError = await avatars.SaveAsync(Account, AvatarFile, cancel);
        AvatarMessage = AvatarError is null ? "头像已更新。各应用下次刷新登录状态时会换成新头像。" : null;
        return Page();
    }

    /// <summary>移除头像,回到首字母。</summary>
    public async Task<IActionResult> OnPostAvatarRemoveAsync(CancellationToken cancel)
    {
        await LoadAsync(cancel);
        FillProfileForm();
        if (Account is null)
        {
            return RedirectToPage("/Account/Login");
        }

        await avatars.RemoveAsync(Account, cancel);
        AvatarMessage = "头像已移除。";
        return Page();
    }

    /// <summary>
    /// 移除一个已接入的应用:吊销本账号在它那里的授权与令牌。
    /// 不要旧口令 —— 这只会让账号**少**一个入口,被顺走的 cookie 拿它做不了坏事。
    /// </summary>
    public async Task<IActionResult> OnPostRevokeAppAsync(string clientId, CancellationToken cancel)
    {
        await LoadAsync(cancel);
        FillProfileForm();
        if (Account is null)
        {
            return RedirectToPage("/Account/Login");
        }

        ClientInfo? app = Apps.FirstOrDefault(a => a.ClientId == clientId);
        AppsMessage = app is not null && await grants.RevokeAsync(Account.Id, clientId, cancel)
                          ? $"已移除 {app.DisplayName}。它在下一次刷新登录状态时会要求重新登录;" +
                            $"已经发出的访问令牌最长还能再用 {AccessTokenLifetime.TotalMinutes:0} 分钟。"
                          : "没有找到这个应用。";
        return Page();
    }

    /// <summary>渲染已登录页面之前,加载这个账号授权过的应用。每个返回 Page() 的分支都要它,集中在这里做。</summary>
    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        PageHandlerExecutedContext executed = await next();
        if (executed.Result is PageResult && executed.Exception is null && Account is not null)
        {
            ConnectedApps = await grants.ListAsync(Account.Id, HttpContext.RequestAborted);
        }
    }

    /// <summary>把库里的值填进资料表单。POST 失败重渲染时不覆盖用户刚敲的内容。</summary>
    private void FillProfileForm()
    {
        if (Account is null || ProfileError is not null)
        {
            return;
        }
        ProfileEmail = Account.Email ?? "";
        ProfileDisplayName = Account.DisplayName;
    }

    private async Task LoadAsync(CancellationToken cancel)
    {
        string? subject = User.FindFirst(Claims.Subject)?.Value;
        Account = subject is null ? null : await accounts.FindByIdAsync(subject, cancel);
    }
}
