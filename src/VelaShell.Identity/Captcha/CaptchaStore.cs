using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace VelaShell.Identity.Captcha;

/// <summary>一条带到期时间的记录:已兑换过的质询,或待使用的验证令牌。</summary>
public sealed class CaptchaRecord
{
    /// <summary>质询 ID,或令牌的 key(<c>id:sha256(secret)</c>)。</summary>
    [BsonId]
    public required string Id { get; set; }

    /// <summary>到期时间(UTC)。TTL 索引按它清理。</summary>
    public required DateTime ExpiresAt { get; set; }
}

/// <summary>
/// 人机验证的两样状态,都是"只能用一次":
/// <list type="bullet">
/// <item>已兑换的质询 —— 防止同一份算力被兑换出两张令牌(capjs-core 里的 <c>consumeNonce</c>)。</item>
/// <item>待使用的令牌 —— 表单提交时取出即删,一张令牌只放行一次提交。</item>
/// </list>
/// "只能用一次"靠唯一键与 <c>FindOneAndDelete</c> 的原子性保证,不靠先查再写。
/// </summary>
public sealed class CaptchaStore(IMongoDatabase database)
{
    private readonly IMongoCollection<CaptchaRecord> _challenges = database.GetCollection<CaptchaRecord>("captcha_challenges");
    private readonly IMongoCollection<CaptchaRecord> _tokens = database.GetCollection<CaptchaRecord>("captcha_tokens");

    /// <summary>TTL 索引:过期的记录由 MongoDB 自己清掉。缺了它,两个集合会随每次登录一直涨。</summary>
    public async Task EnsureIndexesAsync(CancellationToken cancel = default)
    {
        foreach (IMongoCollection<CaptchaRecord> collection in new[] { _challenges, _tokens })
        {
            await collection.Indexes.CreateOneAsync(new CreateIndexModel<CaptchaRecord>(
                Builders<CaptchaRecord>.IndexKeys.Ascending(r => r.ExpiresAt),
                new CreateIndexOptions { Name = "ttl_captcha_expires", ExpireAfter = TimeSpan.Zero }), cancellationToken: cancel);
        }
    }

    /// <summary>认领一道质询。第一次认领返回 true,之后都是 false。</summary>
    public async Task<bool> ClaimChallengeAsync(string id, DateTime expiresAt, CancellationToken cancel = default)
    {
        try
        {
            await _challenges.InsertOneAsync(new CaptchaRecord { Id = id, ExpiresAt = expiresAt }, cancellationToken: cancel);
            return true;
        }
        catch (MongoWriteException e) when (e.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    /// <summary>登记一张令牌。</summary>
    public Task SaveTokenAsync(string key, DateTime expiresAt, CancellationToken cancel = default) =>
        _tokens.InsertOneAsync(new CaptchaRecord { Id = key, ExpiresAt = expiresAt }, cancellationToken: cancel);

    /// <summary>取用一张令牌:存在且没过期就删掉并返回 true。</summary>
    public async Task<bool> ConsumeTokenAsync(string key, CancellationToken cancel = default)
    {
        CaptchaRecord? record = await _tokens.FindOneAndDeleteAsync(r => r.Id == key, cancellationToken: cancel);
        return record is not null && record.ExpiresAt > DateTime.UtcNow;
    }
}
