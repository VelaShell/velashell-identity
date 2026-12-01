using MongoDB.Bson.Serialization.Attributes;

namespace VelaShell.Identity.Settings;

/// <summary>
/// 管理后台保存的系统设置。库里只有一条(<c>_id = "system"</c>)。
///
/// 按**分区**覆盖:某一节为 <c>null</c> 就表示"这一节没在后台改过",沿用部署配置
/// (appsettings / 环境变量);一旦在后台保存,这一节**整节**以库里为准,直到点「恢复为部署配置」。
/// 不做逐项覆盖 —— 那会让"现在这个值到底从哪来"变成一道要逐行查的题。
/// </summary>
public sealed class SystemSettings
{
    /// <summary>唯一的那条文档的标识。</summary>
    public const string SingletonId = "system";

    /// <summary>文档标识。</summary>
    [BsonId]
    public string Id { get; set; } = SingletonId;

    /// <summary>发信设置。</summary>
    public MailSettings? Mail { get; set; }

    /// <summary>注册与口令策略。</summary>
    public RegistrationSettings? Registration { get; set; }

    /// <summary>防爆破参数。</summary>
    public ProtectionSettings? Protection { get; set; }

    /// <summary>最近一次保存的时间(UTC)。也用作多实例之间"有没有变"的判据。</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>最近一次保存的管理员 <c>sub</c>。</summary>
    public string? UpdatedBy { get; set; }
}

/// <summary>发信设置。字段含义同 <see cref="Options.MailOptions" />。</summary>
public sealed class MailSettings
{
    /// <summary>SMTP 主机名。留空 = 关闭发信。</summary>
    public string Host { get; set; } = "";

    /// <summary>SMTP 端口。</summary>
    public int Port { get; set; } = 587;

    /// <summary>是否隐式 TLS。</summary>
    public bool UseImplicitTls { get; set; }

    /// <summary>SMTP 用户名。</summary>
    public string UserName { get; set; } = "";

    /// <summary>
    /// SMTP 口令,**经 DataProtection 加密后**存库。库被拖走不该顺带交出邮箱授权码。
    /// 代价是它与密钥环绑定:<c>identity-keys</c> 卷丢了,这里就解不开,要在后台重填一次。
    /// </summary>
    public string? ProtectedPassword { get; set; }

    /// <summary>发件地址。</summary>
    public string FromAddress { get; set; } = "";

    /// <summary>发件人显示名。</summary>
    public string FromName { get; set; } = "";
}

/// <summary>注册与口令策略。</summary>
public sealed class RegistrationSettings
{
    /// <summary>是否开放自助注册。</summary>
    public bool AllowSelfRegistration { get; set; }

    /// <summary>口令最小长度。</summary>
    public int MinimumPasswordLength { get; set; }

    /// <summary>重置链接有效期。</summary>
    public TimeSpan PasswordResetLifetime { get; set; }

    /// <summary>同一账号两次发重置信的最小间隔。</summary>
    public TimeSpan PasswordResetResendInterval { get; set; }
}

/// <summary>防爆破参数。</summary>
public sealed class ProtectionSettings
{
    /// <summary>连续失败多少次锁定,0 = 不锁。</summary>
    public int MaxFailedAttempts { get; set; }

    /// <summary>锁定时长。</summary>
    public TimeSpan LockoutDuration { get; set; }

    /// <summary>每 IP 每分钟账号表单提交上限,0 = 不限。</summary>
    public int FormPostsPerMinutePerIp { get; set; }

    /// <summary>
    /// 是否要求人机验证。可空:这两项是后来加的,之前保存过的「防爆破」一节里没有它们,
    /// 读出来是 null,意思是"跟随部署配置",而不是被悄悄关掉。
    /// </summary>
    public bool? CaptchaEnabled { get; set; }

    /// <summary>人机验证难度(期望哈希次数)。可空,理由同上。</summary>
    public int? CaptchaDifficulty { get; set; }
}
