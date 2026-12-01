using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using VelaShell.Identity.Captcha;

namespace VelaShell.Identity.Endpoints;

/// <summary>
/// 验证组件(<c>&lt;cap-widget data-cap-api-endpoint="/cap/"&gt;</c>)调的两个端点。
/// 与表单同源,所以不需要 CORS;它们只发令牌、不改任何账号状态,也就不需要防伪令牌。
/// 没开人机验证时一律 404,免得留着一个能被拿来白算的口子。
/// </summary>
public static class CaptchaEndpoints
{
    /// <summary>这两个端点的限速策略名。</summary>
    public const string RateLimitPolicy = "captcha";

    /// <summary>挂上 <c>/cap/challenge</c> 与 <c>/cap/redeem</c>。</summary>
    public static void MapCaptchaEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/cap").ExcludeFromDescription().RequireRateLimiting(RateLimitPolicy);

        group.MapPost("/challenge", (HttpContext context, CaptchaService captcha) =>
        {
            if (!captcha.Active)
            {
                return Results.NotFound();
            }
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(captcha.CreateChallenge(context.Request.Query["wasm"] != "0"));
        });

        // 一份正常的兑换只有几百字节;上限给到 16 KB,别让人拿它往服务端塞大包。
        group.MapPost("/redeem", async (HttpContext context, CaptchaService captcha, CancellationToken cancel) =>
        {
            if (!captcha.Active)
            {
                return Results.NotFound();
            }
            JsonElement body;
            try
            {
                body = await context.Request.ReadFromJsonAsync<JsonElement>(cancel);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or BadHttpRequestException)
            {
                return Results.Json(new { success = false, reason = "invalid_body", error = "请求格式不对。" }, statusCode: 400);
            }

            CaptchaRedeemResult result = await captcha.RedeemAsync(body, cancel);
            context.Response.Headers.CacheControl = "no-store";
            return result.Success
                ? Results.Json(new { success = true, token = result.Token, expires = result.Expires })
                : Results.Json(new { success = false, reason = result.Reason, error = result.Error }, statusCode: 403);
        }).WithMetadata(new RequestSizeLimitAttribute(16 * 1024));
    }
}
