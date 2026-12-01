using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using VelaShell.Identity.Options;

namespace VelaShell.Identity.Mail;

/// <summary>
/// 发信。
///
/// 用 MailKit 而不是 <c>System.Net.Mail.SmtpClient</c>:后者对 STARTTLS 的协商与证书处理
/// 在真实服务商(QQ / 163 / Gmail 这些)面前经常谈不拢,而且微软自己在文档里就不推荐新代码用它。
/// </summary>
public sealed class EmailSender(IOptionsMonitor<MailOptions> options, ILogger<EmailSender> logger)
{
    /// <summary>本部署是否配了发信出口。</summary>
    public bool Enabled => options.CurrentValue.Enabled;

    /// <summary>
    /// 发一封纯文本信。
    ///
    /// **失败只记日志、不抛**,而且调用方(找回口令那条路)也不该把结果告诉用户 ——
    /// "这个地址发得出去 / 发不出去"本身就是一条能被用来枚举账号的信息。
    /// 运维要排查发信问题,看日志。
    /// </summary>
    /// <returns>是否发送成功。仅供日志与测试使用,别把它渲染到页面上。</returns>
    public async Task<bool> SendAsync(string to, string subject, string body, CancellationToken cancel = default) =>
        await TrySendAsync(to, subject, body, cancel) is null;

    /// <summary>
    /// 管理后台的「发一封测试信」。与 <see cref="SendAsync" /> 走同一条路,
    /// 区别只在于把失败原因交还调用方 —— **只能渲染给管理员看**,理由同上。
    /// </summary>
    /// <returns>失败原因;成功为 <c>null</c>。</returns>
    public Task<string?> SendTestAsync(string to, CancellationToken cancel = default) =>
        TrySendAsync(to, "VelaShell 统一认证:测试信",
            $"""
             这是一封由管理后台发出的测试信({DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC)。

             能收到它,说明找回口令的信也发得出去。

             —— VelaShell 统一认证
             """, cancel);

    private async Task<string?> TrySendAsync(string to, string subject, string body, CancellationToken cancel)
    {
        MailOptions mail = options.CurrentValue;
        if (!mail.Enabled)
        {
            logger.LogWarning("没有配置 Mail:Host,发往 {To} 的信没有发出。", to);
            return "本部署没有配置 SMTP 主机,发信处于关闭状态。";
        }

        MimeMessage message = new();
        message.From.Add(new MailboxAddress(mail.FromName, mail.EffectiveFrom));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = body };

        try
        {
            using SmtpClient client = new();
            await client.ConnectAsync(mail.Host, mail.Port,
                mail.UseImplicitTls ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable,
                cancel);
            if (!string.IsNullOrEmpty(mail.UserName))
            {
                await client.AuthenticateAsync(mail.UserName, mail.Password, cancel);
            }
            await client.SendAsync(new SendRequest(message), cancel);
            await client.DisconnectAsync(true, cancel);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 收件地址进日志,信的内容不进 —— 里面装着一次性重置链接。
            logger.LogError(ex, "发往 {To} 的信没有发出。", to);
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }
}
