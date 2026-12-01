using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.PersonalLedger;
using eShop.ClientApp.Services.Settings;
using eShop.ConsumptionCalendar;

namespace eShop.ClientApp.Views;

public sealed partial class PersonalLedgerPage
{
    private static readonly HttpClient WebCalendarHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    private async Task WebCalendarSettingsAsync()
    {
        CheckScope();
        if (_openedScope.Environment.UseMocks)
            throw new InvalidOperationException("请连接平台后再使用网页同步。");

        var services = Handler.MauiContext.Services;
        var endpoint = services.GetRequiredService<ISettingsService>().IdentityEndpointBase.TrimEnd('/') +
            "/api/identity/account/consumption-calendar";
        var identity = services.GetRequiredService<IAppEnvironmentService>().IdentityService;
        using var statusResponse = await SendAsync(HttpMethod.Get, "/status");
        var status = await statusResponse.Content.ReadFromJsonAsync(WebCalendarJson.Default.CalendarSyncState);
        CheckScope();

        const string enable = "开启网页同步";
        const string publish = "同步最新记录";
        const string revoke = "关闭网页同步";
        var action = status.Version is null
            ? await DisplayActionSheetAsync("网页消费日历未开启", "取消", null, enable)
            : await DisplayActionSheetAsync("网页消费日历已开启", "取消", revoke, publish);
        CheckScope();

        if (action == revoke)
        {
            if (!await DisplayAlertAsync("关闭网页同步", "将删除网页上的消费日历副本。本机账本保留。", "关闭", "取消")) return;
            using var response = await SendAsync(HttpMethod.Delete, "");
            _notice.Text = "已关闭网页消费日历同步。";
            return;
        }

        if (action is not (enable or publish)) return;
        await LoadAsync();
        var entries = LedgerCalendarProjection.Create(_entries);
        var message = $"将同步 {entries.Length} 笔支出与退款的日期、分类、币种和金额，供本人登录网页后查看。备注、交易对方和凭据保留在本机。";
        if (!await DisplayAlertAsync(action, message, "确认同步", "取消")) return;
        using var uploaded = await SendAsync(HttpMethod.Put, "",
            JsonContent.Create(new CalendarUpload(status.Version, entries), WebCalendarJson.Default.CalendarUpload));
        _notice.Text = "已同步。登录网页后，打开「我的 → 账号概览」查看消费日历。";

        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string suffix, HttpContent content = null)
        {
            using var request = new HttpRequestMessage(method, endpoint + suffix) { Content = content };
            CheckScope();
            var token = await identity.GetAuthTokenAsync();
            CheckScope();
            if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("请重新登录后同步。");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await WebCalendarHttp.SendAsync(request);
            try
            {
                CheckScope();
                if (response.StatusCode == HttpStatusCode.Conflict)
                    throw new InvalidOperationException("网页同步状态已变化，请重新打开设置。");
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge)
                    throw new InvalidOperationException("部分记录超出网页同步范围，请核对记录数量、金额和分类。");
                response.EnsureSuccessStatusCode();
                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(CalendarSyncState))]
[JsonSerializable(typeof(CalendarUpload))]
internal sealed partial class WebCalendarJson : JsonSerializerContext;
