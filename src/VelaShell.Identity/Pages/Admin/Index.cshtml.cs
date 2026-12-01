using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VelaShell.Identity.Accounts;
using VelaShell.Identity.Mail;
using VelaShell.Identity.Options;
using VelaShell.Identity.Settings;

namespace VelaShell.Identity.Pages.Admin;

/// <summary>
/// 管理后台 · 系统设置:发信、注册与口令策略、防爆破参数。
///
/// 每一节独立保存、独立「恢复为部署配置」。表单上显示的永远是**当前生效值**
/// (库内设置叠在部署配置上的结果),所以第一次打开时看到的就是环境变量里配的那套。
/// 保存后立即生效,不需要重启。
/// </summary>
public sealed class IndexModel(
    AccountStore accounts,
    AdminDirectory admins,
    SettingsStore settings,
    IOptionsMonitor<MailOptions> mail,
    IOptionsMonitor<AccountOptions> policy,
    IOptionsMonitor<CaptchaOptions> captcha,
    EmailSender sender) : AdminPageModel(accounts, admins)
{
    /// <summary>人机验证难度的可调范围。下限再低就形同虚设,上限再高手机上要算十几秒。</summary>
    public const int MinCaptchaDifficulty = 50_000;

    /// <inheritdoc cref="MinCaptchaDifficulty" />
    public const int MaxCaptchaDifficulty = 20_000_000;

    /// <summary>部署配置是不是把人机验证的总闸关了(那样后台开关不生效)。</summary>
    public bool CaptchaDeployDisabled => !captcha.CurrentValue.Enabled;

    private static readonly EmailAddressAttribute EmailCheck = new();

    /// <summary>发信表单。</summary>
    public MailForm Mail { get; private set; } = new();

    /// <summary>注册与口令表单。</summary>
    public RegistrationForm Registration { get; private set; } = new();

    /// <summary>防爆破表单。</summary>
    public ProtectionForm Protection { get; private set; } = new();

    /// <summary>测试信的收件地址。</summary>
    public string TestTo { get; private set; } = "";

    /// <summary>各表单的错误。三张表单在同一页,错误各归各的。</summary>
    public string? MailError { get; private set; }

    /// <inheritdoc cref="MailError" />
    public string? TestError { get; private set; }

    /// <inheritdoc cref="MailError" />
    public string? RegistrationError { get; private set; }

    /// <inheritdoc cref="MailError" />
    public string? ProtectionError { get; private set; }

    /// <summary>当前生效的 SMTP 配置里有没有口令(口令本身永不回显)。</summary>
    public bool HasPassword => !string.IsNullOrEmpty(mail.CurrentValue.Password);

    /// <summary>当前生效的设置是否能发信。</summary>
    public bool MailEnabled => mail.CurrentValue.Enabled;

    /// <summary>库内设置(看哪几节被后台覆盖了、谁在什么时候改的)。</summary>
    public SystemSettings Stored => settings.Current;

    /// <summary>渲染页面。</summary>
    public void OnGet() => Fill();

    /// <summary>保存发信设置。</summary>
    public async Task<IActionResult> OnPostMailAsync([Bind(Prefix = nameof(Mail))] MailForm form, CancellationToken cancel)
    {
        Fill();
        string host = form.Host?.Trim() ?? "";
        string userName = form.UserName?.Trim() ?? "";
        string from = form.FromAddress?.Trim() ?? "";
        MailError = host.Length == 0 ? null
            : Uri.CheckHostName(host) == UriHostNameType.Unknown ? "SMTP 主机名不对:只填主机名(如 smtp.qq.com),不带协议与端口。"
            : form.Port is < 1 or > 65535 ? "端口要在 1~65535 之间。"
            : !IsEmail(from.Length > 0 ? from : userName) ? "发件地址不对:填一个邮箱地址;留空则用 SMTP 用户名,那它就得是邮箱。"
            : null;
        if (MailError is not null)
        {
            Mail = form with { Password = null };
            return Page();
        }

        // 口令框留空 = 沿用当前生效的那个。口令从不回显,所以"没改"与"清空"只能这样区分;
        // 真要去掉认证,把用户名清空即可。
        string password = string.IsNullOrEmpty(form.Password) ? mail.CurrentValue.Password : form.Password;
        await settings.SaveMailAsync(new MailSettings
        {
            Host = host,
            Port = form.Port,
            UseImplicitTls = form.UseImplicitTls,
            UserName = userName,
            ProtectedPassword = userName.Length == 0 || password.Length == 0 ? null : settings.Protect(password),
            FromAddress = from,
            FromName = string.IsNullOrWhiteSpace(form.FromName) ? "VelaShell 统一认证" : form.FromName.Trim()
        }, Operator.Id, cancel);
        Flash = host.Length == 0 ? "已保存:发信已关闭,找回口令页会提示联系管理员。" : "发信设置已保存并生效。建议发一封测试信确认一下。";
        return RedirectToPage(null, null, null, "mail");
    }

    /// <summary>发信设置恢复为部署配置。</summary>
    public async Task<IActionResult> OnPostMailResetAsync(CancellationToken cancel)
    {
        await settings.SaveMailAsync(null, Operator.Id, cancel);
        Flash = "发信设置已恢复为部署配置。";
        return RedirectToPage(null, null, null, "mail");
    }

    /// <summary>用当前生效的发信设置发一封测试信。失败原因原样给管理员看。</summary>
    public async Task<IActionResult> OnPostMailTestAsync(string? testTo, CancellationToken cancel)
    {
        Fill();
        TestTo = testTo?.Trim() ?? "";
        TestError = !IsEmail(TestTo) ? "收件地址不对。" : await sender.SendTestAsync(TestTo, cancel);
        if (TestError is not null)
        {
            return Page();
        }
        Flash = $"测试信已发往 {TestTo},请到收件箱(以及垃圾箱)里看一眼。";
        return RedirectToPage(null, null, null, "mail");
    }

    /// <summary>保存注册与口令策略。</summary>
    public async Task<IActionResult> OnPostRegistrationAsync([Bind(Prefix = nameof(Registration))] RegistrationForm form,
                                                            CancellationToken cancel)
    {
        Fill();
        RegistrationError = form.MinimumPasswordLength is < 6 or > 128 ? "口令最小长度要在 6~128 之间。"
            : form.PasswordResetLifetimeMinutes is < 5 or > 1440 ? "重置链接有效期要在 5~1440 分钟之间。"
            : form.PasswordResetResendIntervalMinutes is < 0 or > 60 ? "重发间隔要在 0~60 分钟之间。"
            : null;
        if (RegistrationError is not null)
        {
            Registration = form;
            return Page();
        }

        await settings.SaveRegistrationAsync(new RegistrationSettings
        {
            AllowSelfRegistration = form.AllowSelfRegistration,
            MinimumPasswordLength = form.MinimumPasswordLength,
            PasswordResetLifetime = TimeSpan.FromMinutes(form.PasswordResetLifetimeMinutes),
            PasswordResetResendInterval = TimeSpan.FromMinutes(form.PasswordResetResendIntervalMinutes)
        }, Operator.Id, cancel);
        Flash = "注册与口令策略已保存并生效。新的口令长度只约束之后设置的口令,已有口令不受影响。";
        return RedirectToPage(null, null, null, "registration");
    }

    /// <summary>注册与口令策略恢复为部署配置。</summary>
    public async Task<IActionResult> OnPostRegistrationResetAsync(CancellationToken cancel)
    {
        await settings.SaveRegistrationAsync(null, Operator.Id, cancel);
        Flash = "注册与口令策略已恢复为部署配置。";
        return RedirectToPage(null, null, null, "registration");
    }

    /// <summary>保存防爆破参数。</summary>
    public async Task<IActionResult> OnPostProtectionAsync([Bind(Prefix = nameof(Protection))] ProtectionForm form,
                                                          CancellationToken cancel)
    {
        Fill();
        ProtectionError = form.MaxFailedAttempts is < 0 or > 100 ? "锁定阈值要在 0~100 之间(0 = 不锁)。"
            : form.LockoutMinutes is < 1 or > 1440 ? "锁定时长要在 1~1440 分钟之间。"
            : form.FormPostsPerMinutePerIp is < 0 or > 1000 ? "每分钟表单次数要在 0~1000 之间(0 = 不限)。"
            : form.CaptchaDifficulty is < MinCaptchaDifficulty or > MaxCaptchaDifficulty
                ? $"人机验证难度要在 {MinCaptchaDifficulty:N0}~{MaxCaptchaDifficulty:N0} 之间。"
            : null;
        if (ProtectionError is not null)
        {
            Protection = form;
            return Page();
        }

        await settings.SaveProtectionAsync(new ProtectionSettings
        {
            MaxFailedAttempts = form.MaxFailedAttempts,
            LockoutDuration = TimeSpan.FromMinutes(form.LockoutMinutes),
            FormPostsPerMinutePerIp = form.FormPostsPerMinutePerIp,
            CaptchaEnabled = form.CaptchaEnabled,
            CaptchaDifficulty = form.CaptchaDifficulty
        }, Operator.Id, cancel);
        Flash = "防爆破参数已保存并生效。";
        return RedirectToPage(null, null, null, "protection");
    }

    /// <summary>防爆破参数恢复为部署配置。</summary>
    public async Task<IActionResult> OnPostProtectionResetAsync(CancellationToken cancel)
    {
        await settings.SaveProtectionAsync(null, Operator.Id, cancel);
        Flash = "防爆破参数已恢复为部署配置。";
        return RedirectToPage(null, null, null, "protection");
    }

    /// <summary>三张表单都填上当前生效值。POST 出错时,只有出错的那张会被换回用户刚提交的内容。</summary>
    private void Fill()
    {
        MailOptions m = mail.CurrentValue;
        Mail = new()
        {
            Host = m.Host, Port = m.Port, UseImplicitTls = m.UseImplicitTls, UserName = m.UserName,
            FromAddress = m.FromAddress, FromName = m.FromName
        };
        AccountOptions a = policy.CurrentValue;
        Registration = new()
        {
            AllowSelfRegistration = a.AllowSelfRegistration,
            MinimumPasswordLength = a.MinimumPasswordLength,
            PasswordResetLifetimeMinutes = (int)a.PasswordResetLifetime.TotalMinutes,
            PasswordResetResendIntervalMinutes = (int)a.PasswordResetResendInterval.TotalMinutes
        };
        Protection = new()
        {
            MaxFailedAttempts = a.MaxFailedAttempts,
            LockoutMinutes = (int)a.LockoutDuration.TotalMinutes,
            FormPostsPerMinutePerIp = a.FormPostsPerMinutePerIp,
            // 后台没设置过时显示"开",即跟随部署配置的默认;总闸关着时页面会另外说明。
            CaptchaEnabled = captcha.CurrentValue.AdminEnabled ?? true,
            CaptchaDifficulty = captcha.CurrentValue.Difficulty
        };
        TestTo = Operator.Email ?? "";
    }

    private static bool IsEmail(string value) => value.Contains('@') && EmailCheck.IsValid(value);

    /// <summary>发信表单。</summary>
    public sealed record MailForm
    {
        /// <summary>SMTP 主机名,留空 = 关闭发信。</summary>
        public string Host { get; set; } = "";

        /// <summary>端口。</summary>
        public int Port { get; set; } = 587;

        /// <summary>隐式 TLS(465)。</summary>
        public bool UseImplicitTls { get; set; }

        /// <summary>用户名。</summary>
        public string UserName { get; set; } = "";

        /// <summary>口令,留空 = 不改。</summary>
        public string? Password { get; set; }

        /// <summary>发件地址。</summary>
        public string FromAddress { get; set; } = "";

        /// <summary>发件人显示名。</summary>
        public string FromName { get; set; } = "";
    }

    /// <summary>注册与口令表单。时长在表单上一律按分钟。</summary>
    public sealed record RegistrationForm
    {
        /// <summary>开放自助注册。</summary>
        public bool AllowSelfRegistration { get; set; }

        /// <summary>口令最小长度。</summary>
        public int MinimumPasswordLength { get; set; }

        /// <summary>重置链接有效期(分钟)。</summary>
        public int PasswordResetLifetimeMinutes { get; set; }

        /// <summary>重发间隔(分钟)。</summary>
        public int PasswordResetResendIntervalMinutes { get; set; }
    }

    /// <summary>防爆破表单。</summary>
    public sealed record ProtectionForm
    {
        /// <summary>连续失败多少次锁定。</summary>
        public int MaxFailedAttempts { get; set; }

        /// <summary>锁定时长(分钟)。</summary>
        public int LockoutMinutes { get; set; }

        /// <summary>每 IP 每分钟表单提交上限。</summary>
        public int FormPostsPerMinutePerIp { get; set; }

        /// <summary>登录、注册、找回口令是否要求人机验证。</summary>
        public bool CaptchaEnabled { get; set; }

        /// <summary>人机验证难度(期望哈希次数)。</summary>
        public int CaptchaDifficulty { get; set; }
    }
}
