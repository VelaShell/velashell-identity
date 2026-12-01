using VelaShell.Identity.Accounts;

namespace VelaShell.Identity.Pages;

/// <summary>头像的渲染参数(见 <c>_Avatar.cshtml</c>):有图显示图,没图显示首字母。</summary>
/// <param name="Initials">首字母。</param>
/// <param name="Url">头像地址;没有头像为空。</param>
/// <param name="Size">尺寸类(<c>avatar-sm</c> / <c>avatar-lg</c>),留空为默认尺寸。</param>
/// <param name="Id">元素 id,头像上传要按它找到预览位。</param>
public sealed record AvatarView(string Initials, string? Url, string? Size = null, string? Id = null)
{
    /// <summary>按账号生成。</summary>
    public static AvatarView Of(IdentityAccount account, string? size = null, string? id = null)
    {
        string name = account.DisplayName ?? account.UserName;
        return new(name.Length > 0 ? name[..1].ToUpperInvariant() : "?", AvatarStore.PathOf(account), size, id);
    }
}
