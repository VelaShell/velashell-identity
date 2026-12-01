using VelaShell.Identity.Accounts;

namespace VelaShell.Identity.Endpoints;

/// <summary>
/// 头像。**公开可读**:它要出现在下游(插件页、评价)上,而那里看的人不一定登录过;
/// 拿到地址的人本来也已经看得到这个 sub 的公开资料。
/// </summary>
public static class AvatarEndpoints
{
    /// <summary>挂上 <c>GET /avatars/{sub}</c>。</summary>
    public static void MapAvatarEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/avatars/{id}", GetAsync).AllowAnonymous().ExcludeFromDescription();

    private static async Task<IResult> GetAsync(string id, string? v, HttpContext context, AvatarStore avatars,
                                                CancellationToken cancel)
    {
        AvatarImage? image = await avatars.FindAsync(id, cancel);
        if (image is null)
        {
            return Results.NotFound();
        }

        IHeaderDictionary headers = context.Response.Headers;
        // 类型是存图时按文件头判定的;nosniff 再加一道,别让浏览器自己"猜"出个 text/html。
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        // 带对了版本号的地址内容永不变,可以永久缓存;不带或带错的只给短缓存,换图后很快能看到新的。
        headers.CacheControl = v == image.Version ? "public, max-age=31536000, immutable" : "public, max-age=300";
        return Results.File(image.Data, image.ContentType, entityTag: new($"\"{image.Version}\""));
    }
}
