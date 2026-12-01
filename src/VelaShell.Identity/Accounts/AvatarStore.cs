using System.Buffers.Binary;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace VelaShell.Identity.Accounts;

/// <summary>库里的一张头像。<c>_id</c> 就是账号的 <c>sub</c>:一人一张,换图即覆盖。</summary>
public sealed class AvatarImage
{
    /// <summary>账号标识。</summary>
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public required string Id { get; set; }

    /// <summary>由文件头判定出的类型,**不是**上传时浏览器报的那个。</summary>
    public required string ContentType { get; set; }

    /// <summary>图片字节。</summary>
    public required byte[] Data { get; set; }

    /// <summary>与 <see cref="IdentityAccount.AvatarVersion" /> 一致。</summary>
    public required string Version { get; set; }
}

/// <summary>
/// 头像的存取与校验。
///
/// 图存 MongoDB 而不是磁盘:本服务的持久化只有库和 <c>identity-keys</c> 卷两样,
/// 为几十 KB 一张的小图再多一个要备份的卷不划算。浏览器端会先把图裁成 256×256 再传,
/// 正常一张只有一二十 KB;服务端的上限是给不跑脚本的浏览器与恶意请求兜底的。
/// </summary>
public sealed class AvatarStore(IMongoDatabase database, AccountStore accounts)
{
    /// <summary>上传大小上限。</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>
    /// 宽高上限。头像会出现在下游页面上,一张 1 MB、却声明成 30000×30000 的 PNG
    /// 解码出来要占几个 GB —— 那是能把看到它的人的浏览器标签页撑崩的"解压炸弹"。
    /// </summary>
    public const int MaxDimension = 4096;

    private readonly IMongoCollection<AvatarImage> _avatars = database.GetCollection<AvatarImage>("avatars");

    /// <summary>按 <c>sub</c> 取头像。</summary>
    public async Task<AvatarImage?> FindAsync(string id, CancellationToken cancel = default) =>
        ObjectId.TryParse(id, out _) ? await _avatars.Find(a => a.Id == id).FirstOrDefaultAsync(cancel) : null;

    /// <summary>校验并保存一张头像。成功时同步写回账号的头像版本。</summary>
    /// <returns>失败原因;成功为 <c>null</c>。</returns>
    public async Task<string?> SaveAsync(IdentityAccount account, IFormFile? file, CancellationToken cancel = default)
    {
        if (file is null || file.Length == 0)
        {
            return "请选择一张图片。";
        }
        if (file.Length > MaxBytes)
        {
            return $"图片不能超过 {MaxBytes / 1024} KB。";
        }

        byte[] data = new byte[file.Length];
        await using (Stream stream = file.OpenReadStream())
        {
            await stream.ReadExactlyAsync(data, cancel);
        }

        // 只认三种位图,类型一律由文件头判定。SVG 不收:它是能带脚本的文档,不是图片。
        if (Sniff(data) is not { } image)
        {
            return "只支持 PNG、JPEG 或 WebP 格式的图片。";
        }
        if (image.Width <= 0 || image.Height <= 0 || image.Width > MaxDimension || image.Height > MaxDimension)
        {
            return $"图片尺寸不能超过 {MaxDimension}×{MaxDimension}。";
        }

        string version = Guid.NewGuid().ToString("N")[..12];
        await _avatars.ReplaceOneAsync(a => a.Id == account.Id,
            new AvatarImage { Id = account.Id, ContentType = image.ContentType, Data = data, Version = version },
            new ReplaceOptions { IsUpsert = true }, cancel);
        await accounts.SetAvatarVersionAsync(account.Id, version, cancel);
        account.AvatarVersion = version;
        return null;
    }

    /// <summary>移除头像,回到首字母。</summary>
    public async Task RemoveAsync(IdentityAccount account, CancellationToken cancel = default)
    {
        await _avatars.DeleteOneAsync(a => a.Id == account.Id, cancel);
        await accounts.SetAvatarVersionAsync(account.Id, null, cancel);
        account.AvatarVersion = null;
    }

    /// <summary>
    /// 头像的对外地址(相对路径)。<c>null</c> = 没有头像。
    /// 版本号进查询串,头像端点据此给出永久缓存。
    /// </summary>
    public static string? PathOf(IdentityAccount account) =>
        account.AvatarVersion is { } version ? $"/avatars/{account.Id}?v={version}" : null;

    private readonly record struct SniffedImage(string ContentType, int Width, int Height);

    /// <summary>认文件头并读出宽高。认不出就是 <c>null</c>。</summary>
    private static SniffedImage? Sniff(ReadOnlySpan<byte> d)
    {
        // PNG:8 字节签名之后第一块必然是 IHDR,宽高是其中两个大端 int。
        if (d.Length >= 24 && d[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return new("image/png", BinaryPrimitives.ReadInt32BigEndian(d[16..]), BinaryPrimitives.ReadInt32BigEndian(d[20..]));
        }

        // JPEG:沿着段往后走,直到碰上某个 SOFn 段,宽高在它里面。
        if (d.Length >= 4 && d[0] == 0xFF && d[1] == 0xD8)
        {
            int i = 2;
            while (i + 9 < d.Length)
            {
                if (d[i] != 0xFF)
                {
                    return null;
                }
                byte marker = d[i + 1];
                if (marker == 0xFF)
                {
                    i++;
                    continue;
                }
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                {
                    return new("image/jpeg", BinaryPrimitives.ReadUInt16BigEndian(d[(i + 7)..]),
                        BinaryPrimitives.ReadUInt16BigEndian(d[(i + 5)..]));
                }
                i += 2 + BinaryPrimitives.ReadUInt16BigEndian(d[(i + 2)..]);
            }
            return null;
        }

        // WebP:RIFF 容器,第一块是 VP8 / VP8L / VP8X 之一,三者各有各的宽高写法。
        if (d.Length >= 30 && d[..4].SequenceEqual("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8))
        {
            ReadOnlySpan<byte> chunk = d[12..16];
            if (chunk.SequenceEqual("VP8 "u8))
            {
                return new("image/webp", BinaryPrimitives.ReadUInt16LittleEndian(d[26..]) & 0x3FFF,
                    BinaryPrimitives.ReadUInt16LittleEndian(d[28..]) & 0x3FFF);
            }
            if (chunk.SequenceEqual("VP8L"u8))
            {
                return new("image/webp", 1 + (((d[22] & 0x3F) << 8) | d[21]),
                    1 + (((d[24] & 0x0F) << 10) | (d[23] << 2) | ((d[22] & 0xC0) >> 6)));
            }
            if (chunk.SequenceEqual("VP8X"u8))
            {
                return new("image/webp", 1 + (d[24] | (d[25] << 8) | (d[26] << 16)), 1 + (d[27] | (d[28] << 8) | (d[29] << 16)));
            }
        }
        return null;
    }
}
