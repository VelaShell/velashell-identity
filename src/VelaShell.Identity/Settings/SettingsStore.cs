using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using MongoDB.Driver;
using VelaShell.Identity.Options;

namespace VelaShell.Identity.Settings;

/// <summary>
/// 后台系统设置的读写,以及把它叠加到 <see cref="MailOptions" /> / <see cref="AccountOptions" /> 上。
///
/// 叠加走的是选项框架自己的路子(<see cref="IPostConfigureOptions{TOptions}" /> + 变更令牌),
/// 所以消费方只要用 <see cref="IOptionsMonitor{TOptions}" /> 读 <c>CurrentValue</c>,
/// 后台一保存就立即生效,不必知道"设置还有库里这一层"。
/// **用 <see cref="IOptions{TOptions}" /> 读的地方拿到的是第一次求值时的快照,永远看不到后台的修改** ——
/// 新代码读这两类选项时别用它。
///
/// 内存里只放一份快照,请求路径上不查库。多实例部署时其它实例靠 <see cref="SettingsSyncWorker" />
/// 定期回读,最多晚一个周期。
/// </summary>
public sealed class SettingsStore(IMongoDatabase database, IDataProtectionProvider protection, ILogger<SettingsStore> logger)
{
    private readonly IMongoCollection<SystemSettings> _settings = database.GetCollection<SystemSettings>("settings");
    private readonly IDataProtector _protector = protection.CreateProtector("VelaShell.Identity.Settings.MailPassword");
    private readonly Lock _gate = new();
    private CancellationTokenSource _changed = new();

    /// <summary>当前生效的库内设置。没加载过或库里没有时是一份全空的设置。</summary>
    public SystemSettings Current { get; private set; } = new();

    /// <summary>设置变了就触发。选项框架靠它把缓存的选项作废、重新求值。</summary>
    public IChangeToken GetChangeToken()
    {
        lock (_gate)
        {
            return new CancellationChangeToken(_changed.Token);
        }
    }

    /// <summary>从库里回读。内容没变就不触发变更,免得定期同步把选项缓存一遍遍冲掉。</summary>
    public async Task LoadAsync(CancellationToken cancel = default)
    {
        SystemSettings loaded = await _settings.Find(s => s.Id == SystemSettings.SingletonId).FirstOrDefaultAsync(cancel) ?? new();
        if (loaded.UpdatedAt != Current.UpdatedAt || loaded.UpdatedBy != Current.UpdatedBy)
        {
            Publish(loaded);
        }
    }

    /// <summary>保存发信设置。<paramref name="settings" /> 为 <c>null</c> = 恢复为部署配置。</summary>
    public Task SaveMailAsync(MailSettings? settings, string by, CancellationToken cancel = default) =>
        SaveAsync(Builders<SystemSettings>.Update.Set(s => s.Mail, settings), by, cancel);

    /// <summary>保存注册与口令策略。<c>null</c> = 恢复为部署配置。</summary>
    public Task SaveRegistrationAsync(RegistrationSettings? settings, string by, CancellationToken cancel = default) =>
        SaveAsync(Builders<SystemSettings>.Update.Set(s => s.Registration, settings), by, cancel);

    /// <summary>保存防爆破参数。<c>null</c> = 恢复为部署配置。</summary>
    public Task SaveProtectionAsync(ProtectionSettings? settings, string by, CancellationToken cancel = default) =>
        SaveAsync(Builders<SystemSettings>.Update.Set(s => s.Protection, settings), by, cancel);

    /// <summary>加密 SMTP 口令以便存库。</summary>
    public string Protect(string password) => _protector.Protect(password);

    /// <summary>
    /// 解开库里的 SMTP 口令。解不开(密钥环换过)时返回空并记日志 ——
    /// 发信会因认证失败而失败,日志与后台都会提示去重填,而不是让整个服务起不来。
    /// </summary>
    public string Unprotect(string? protectedPassword)
    {
        if (string.IsNullOrEmpty(protectedPassword))
        {
            return "";
        }
        try
        {
            return _protector.Unprotect(protectedPassword);
        }
        catch (CryptographicException e)
        {
            logger.LogError(e, "后台保存的 SMTP 口令解不开(DataProtection 密钥环可能换过),请到管理后台重新填写。");
            return "";
        }
    }

    private async Task SaveAsync(UpdateDefinition<SystemSettings> update, string by, CancellationToken cancel)
    {
        await _settings.UpdateOneAsync(s => s.Id == SystemSettings.SingletonId,
            update.Set(s => s.UpdatedAt, DateTime.UtcNow).Set(s => s.UpdatedBy, by),
            new UpdateOptions { IsUpsert = true }, cancel);
        await LoadAsync(cancel);
    }

    private void Publish(SystemSettings settings)
    {
        CancellationTokenSource previous;
        lock (_gate)
        {
            Current = settings;
            previous = _changed;
            _changed = new();
        }
        previous.Cancel();
        previous.Dispose();
    }
}

/// <summary>把库内设置叠加到部署配置上。</summary>
public sealed class SettingsOverrides(SettingsStore store)
    : IPostConfigureOptions<MailOptions>, IPostConfigureOptions<AccountOptions>, IPostConfigureOptions<CaptchaOptions>
{
    /// <inheritdoc />
    public void PostConfigure(string? name, CaptchaOptions options)
    {
        // 只叠后台的开关与难度;部署配置的 Enabled 是总闸,不动它(见 CaptchaOptions.Enabled)。
        if (store.Current.Protection is { } protection)
        {
            options.AdminEnabled = protection.CaptchaEnabled;
            options.Difficulty = protection.CaptchaDifficulty ?? options.Difficulty;
        }
    }

    /// <inheritdoc />
    public void PostConfigure(string? name, MailOptions options)
    {
        if (store.Current.Mail is not { } mail)
        {
            return;
        }
        options.Host = mail.Host;
        options.Port = mail.Port;
        options.UseImplicitTls = mail.UseImplicitTls;
        options.UserName = mail.UserName;
        options.Password = store.Unprotect(mail.ProtectedPassword);
        options.FromAddress = mail.FromAddress;
        options.FromName = mail.FromName;
    }

    /// <inheritdoc />
    public void PostConfigure(string? name, AccountOptions options)
    {
        // Bootstrap 不在后台可改的范围:它只在空库首次启动时用一次,后台出现时它早已用完。
        if (store.Current.Registration is { } registration)
        {
            options.AllowSelfRegistration = registration.AllowSelfRegistration;
            options.MinimumPasswordLength = registration.MinimumPasswordLength;
            options.PasswordResetLifetime = registration.PasswordResetLifetime;
            options.PasswordResetResendInterval = registration.PasswordResetResendInterval;
        }
        if (store.Current.Protection is { } protection)
        {
            options.MaxFailedAttempts = protection.MaxFailedAttempts;
            options.LockoutDuration = protection.LockoutDuration;
            options.FormPostsPerMinutePerIp = protection.FormPostsPerMinutePerIp;
        }
    }
}

/// <summary>让 <see cref="IOptionsMonitor{TOptions}" /> 在后台保存之后丢掉旧值。</summary>
public sealed class SettingsChangeTokenSource<TOptions>(SettingsStore store) : IOptionsChangeTokenSource<TOptions>
{
    /// <inheritdoc />
    public string Name => Microsoft.Extensions.Options.Options.DefaultName;

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => store.GetChangeToken();
}

/// <summary>
/// 启动时先把库内设置读进来(在开始接请求之前),之后每分钟回读一次。
/// 回读是给多实例部署的:在 A 实例上保存,B 实例最多一分钟后跟上。
/// </summary>
public sealed class SettingsSyncWorker(SettingsStore store, ILogger<SettingsSyncWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <inheritdoc />
    public override async Task StartAsync(CancellationToken cancel)
    {
        await store.LoadAsync(cancel);
        await base.StartAsync(cancel);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken cancel)
    {
        using PeriodicTimer timer = new(Interval);
        while (await timer.WaitForNextTickAsync(cancel))
        {
            try
            {
                await store.LoadAsync(cancel);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "回读系统设置失败,沿用内存里的那份,{Interval} 后重试。", Interval);
            }
        }
    }
}
