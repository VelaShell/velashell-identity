using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using VelaShell.Identity.Accounts;
using VelaShell.Identity.Options;

namespace VelaShell.Identity.Pages.Admin;

/// <summary>
/// 管理后台 · 用户管理:查账号、停用 / 启用、解除锁定。
///
/// 刻意**没有**"删除账号"与"改 sub":<c>_id</c> 就是 sub,下游存的归属关系全指向它,
/// 删了或换了都等于让那些记录失去主人。要让一个人进不来,停用就够了。
/// </summary>
public sealed class UsersModel(AccountStore accounts, AdminDirectory admins) : AdminPageModel(accounts, admins)
{
    /// <summary>每页条数。</summary>
    public const int PageSize = 20;

    /// <summary>搜索关键词:用户名、邮箱(子串)或 sub。</summary>
    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Keyword { get; set; }

    /// <summary>页码,从 1 开始。</summary>
    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    /// <summary>当前页的账号。</summary>
    public IReadOnlyList<IdentityAccount> Items { get; private set; } = [];

    /// <summary>命中总数。</summary>
    public long Total { get; private set; }

    /// <summary>总页数。</summary>
    public int PageCount => (int)Math.Max(1, (Total + PageSize - 1) / PageSize);

    /// <summary>这个 sub 是不是管理员(列表上标一下)。</summary>
    public bool IsAdmin(string subject) => AdminList.IsAdmin(subject);

    /// <summary>列出账号。</summary>
    public async Task OnGetAsync(CancellationToken cancel)
    {
        PageNumber = Math.Max(1, PageNumber);
        (Items, Total) = await Store.SearchAsync(Keyword, PageNumber, PageSize, cancel);
    }

    /// <summary>停用。不能停用自己 —— 那会把唯一的管理员关在门外,而后台没有"找回管理员"这条路。</summary>
    public Task<IActionResult> OnPostDisableAsync(string id, CancellationToken cancel) =>
        ActAsync(id, async account =>
        {
            if (account.Id == Operator.Id)
            {
                return "不能停用自己。";
            }
            await Store.SetDisabledAsync(account.Id, true, cancel);
            return $"已停用 {account.UserName}。它在所有设备上的会话立即失效,刷新令牌换不出新的访问令牌。";
        }, cancel);

    /// <summary>启用。</summary>
    public Task<IActionResult> OnPostEnableAsync(string id, CancellationToken cancel) =>
        ActAsync(id, async account =>
        {
            await Store.SetDisabledAsync(account.Id, false, cancel);
            return $"已启用 {account.UserName}。";
        }, cancel);

    /// <summary>解除锁定。</summary>
    public Task<IActionResult> OnPostUnlockAsync(string id, CancellationToken cancel) =>
        ActAsync(id, async account =>
        {
            await Store.UnlockAsync(account.Id, cancel);
            return $"已解除 {account.UserName} 的锁定。";
        }, cancel);

    /// <summary>找到账号、做事、带着提示回到原来那一页(保留搜索词与页码)。</summary>
    private async Task<IActionResult> ActAsync(string id, Func<IdentityAccount, Task<string>> action, CancellationToken cancel)
    {
        IdentityAccount? account = !ObjectId.TryParse(id, out _) ? null : await Store.FindByIdAsync(id, cancel);
        Flash = account is null ? "没有找到这个账号。" : await action(account);
        return RedirectToPage(new { q = Keyword, p = PageNumber });
    }
}
