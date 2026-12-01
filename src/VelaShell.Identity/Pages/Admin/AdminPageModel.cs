using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VelaShell.Identity.Accounts;
using VelaShell.Identity.Options;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace VelaShell.Identity.Pages.Admin;

/// <summary>后台左侧导航(<c>_AdminShell.cshtml</c>)的参数。</summary>
/// <param name="Operator">当前管理员。</param>
/// <param name="Active">当前在哪一页:<c>settings</c> / <c>users</c>。</param>
public sealed record AdminShellView(IdentityAccount Operator, string Active);

/// <summary>
/// 管理后台各页的公共底座:每个处理方法执行之前核一次"是不是管理员"。
///
/// 不是管理员一律回 404 而不是 403 —— 没必要告诉一个普通账号"这里有个后台,只是你进不去"。
/// 没登录的人到不了这里:<c>AuthorizeFolder("/Admin")</c> 先把他们送去了登录页。
/// </summary>
public abstract class AdminPageModel(AccountStore accounts, AdminDirectory admins) : PageModel
{
    /// <summary>账号读写。派生页直接用它,不必再各自注入一份。</summary>
    protected AccountStore Store { get; } = accounts;

    /// <summary>管理员名单。</summary>
    protected AdminDirectory AdminList { get; } = admins;

    /// <summary>当前操作的管理员。</summary>
    public IdentityAccount Operator { get; private set; } = null!;

    /// <summary>上一次操作的结果提示(PRG:写完就重定向,提示经 TempData 带过来)。</summary>
    [TempData]
    public string? Flash { get; set; }

    /// <inheritdoc />
    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        string? subject = User.FindFirst(Claims.Subject)?.Value;
        IdentityAccount? account = AdminList.IsAdmin(subject) ? await Store.FindByIdAsync(subject!, HttpContext.RequestAborted) : null;
        if (account is null || account.IsDisabled)
        {
            context.Result = NotFound();
            return;
        }
        Operator = account;
        await next();
    }
}
