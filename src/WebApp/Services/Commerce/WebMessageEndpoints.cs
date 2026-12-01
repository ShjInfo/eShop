using System.Net;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace eShop.WebApp.Services.Commerce;

public static class WebMessageEndpoints
{
    public static string DraftUrl(Guid id) => "/messages/compose?id=" + id.ToString("D");
    private static string Preview(WebPrivateMessage message)
    {
        var text = (message.Subject + " · " + message.Text).Replace('\r', ' ').Replace('\n', ' ');
        return text.Length > 150 ? text[..150] + "…" : text;
    }
    public static void MapWebMessages(this WebApplication app)
    {
        app.MapGet("/messages/preview", async (HttpContext http, WebStoreContext context, WebStoreClient client, WebStoreForms forms) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            try
            {
                var account = context.Account();
                // Independent letters from the same sender must remain separate notifications.
                var rows = (await client.MessagesAsync()).Where(row => row.IsIncoming).GroupBy(row => row.ThreadId)
                    .Select(group => new { Message = group.OrderByDescending(row => row.CreatedOnUtc).First(), Unread = group.Any(row => !row.IsRead) })
                    .OrderByDescending(row => row.Message.CreatedOnUtc).ThenBy(row => row.Message.ThreadId)
                    .Select(row => new
                    {
                        Name = row.Message.FromName, Preview = Preview(row.Message), row.Unread,
                        Id = row.Message.ThreadId.ToString("D"),
                        Stamp = row.Message.CreatedOnUtc.Ticks.ToString(),
                        Url = $"/messages/{row.Message.ThreadId:D}",
                        ReadToken = forms.Protect(account, "notification-read", order: row.Message.ThreadId),
                        Time = DateTime.SpecifyKind(row.Message.CreatedOnUtc, DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm")
                    });
                return Results.Json(new { Account = account.Subject, Rows = rows, Unread = Math.Max(0, (await client.UnreadMessagesAsync()).Count) });
            }
            catch (WebWorkspaceException failure) { return Results.Problem(statusCode: (int)failure.Status); }
            catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            { return Results.StatusCode(503); }
        }).RequireAuthorization();
        app.MapPost("/messages/notifications/read", async (HttpContext http, IAntiforgery anti,
            WebStoreContext context, WebStoreForms forms, WebStoreClient client) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            try
            {
                if (!http.Request.HasFormContentType) return Results.BadRequest();
                await anti.ValidateRequestAsync(http);
                var form = await http.Request.ReadFormAsync(http.RequestAborted);
                var account = context.Account();
                var intent = forms.Read(form["Token"], account, "notification-read");
                var unread = await client.ReadMessagesAsync(intent.OrderId);
                return Results.Json(new { Account = account.Subject, Count = Math.Max(0, unread.Count) });
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新通知。"); }
            catch (WebWorkspaceException failure) { return Results.Problem(detail: failure.Message, statusCode: (int)failure.Status); }
            catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException)
            { return Results.Problem(detail: "暂时无法标记已读，请重试。", statusCode: 503); }
        }).RequireAuthorization();
        app.MapGet("/messages/unread-count",async(HttpContext http,WebStoreContext context,WebStoreClient client)=>
        {
            http.Response.Headers.CacheControl="private, no-store";
            try{
                var account=context.Account();
                var unread=await client.UnreadMessagesAsync();
                return Results.Json(new { Account=account.Subject, Count=Math.Max(0,unread.Count) });
            }
            catch(WebWorkspaceException failure){return Results.Problem(statusCode:(int)failure.Status);}
            catch(Exception failure)when(failure is HttpRequestException or TaskCanceledException){return Results.StatusCode(503);}
        }).RequireAuthorization();
        app.MapGet("/messages/draft-state/{id:guid}", async (Guid id, HttpContext http, WebMessageService service) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            try { return Results.Json(State(await service.LoadByIdAsync(id), service)); }
            catch (WebWorkspaceException failure) { return Results.Problem(detail: failure.Message, statusCode: (int)failure.Status); }
        }).RequireAuthorization();
        foreach (var action in new[] { "prepare", "save", "send", "edit", "read", "remove-attachment" })
        {
            var operation = action;
            app.MapPost("/messages/" + operation, async (HttpContext http, IAntiforgery anti,
                WebMessageService service, WebStoreContext context, WebStoreForms forms, WebStoreClient client, WebMessageOutbox outbox) =>
            {
                try
                {
                    var bodyLimit = http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                    if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = 24 * 1024 * 1024;
                    if (!http.Request.HasFormContentType) return Results.BadRequest("请使用网页表单提交。");
                    await anti.ValidateRequestAsync(http);
                    var form = await http.Request.ReadFormAsync(http.RequestAborted);
                    var token = form["Token"].ToString();
                    if (operation == "read")
                    {
                        var intent = forms.Read(token, context.Account(), "message-read");
                        await client.ReadMessagesAsync(intent.OrderId);
                        return Results.LocalRedirect($"/messages/{intent.OrderId:D}");
                    }
                    if (operation == "edit")
                    {
                        var editedToken = await service.EditAsync(token, form["RemoveFiles"] == "true",
                        form.ContainsKey("Recipient") ? form["Recipient"].ToString() : null, form.ContainsKey("Title") ? form["Title"].ToString() : null,
                        form.ContainsKey("Text") ? form["Text"].ToString() : null);
                        return Results.LocalRedirect(DraftUrl((await service.LoadAsync(editedToken)).Id));
                    }
                    if(operation=="remove-attachment")
                    {
                        if(!int.TryParse(form["RemoveAttachment"],out var index)||form.Files.Any(f=>f.Length>0))return Results.BadRequest("请先保存新选附件，再移除已保存附件。");
                        await service.RemoveAttachmentAsync(token,index,form["Recipient"],form["Title"],form["Text"]);
                    }
                    else if (operation == "prepare") await service.PrepareAsync(token, form["Recipient"], form["Title"], form["Text"], form.Files);
                    else if (operation == "save") await service.SaveAsync(token, form["Recipient"], form["Title"], form["Text"], form.Files,
                        Guid.TryParse(form["Editor"], out var editor) ? editor : null, long.TryParse(form["Sequence"], out var sequence) ? sequence : 0);
                    else await service.SendAsync(token);
                    var draft = await service.LoadAsync(token);
                    if (draft.Sent) outbox.Add(draft.Thread ?? draft.Id);
                    if (operation is "save" or "remove-attachment" && (http.Request.Headers["X-Message-Autosave"] == "true" || form["Autosave"] == "true")) return Results.Json(State(draft, service));
                    return Results.LocalRedirect(DraftUrl(draft.Id));
                }
                catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请重新打开私信表单。"); }
                catch (WebWorkspaceException failure) { return Results.Problem(detail: failure.Message, statusCode: (int)failure.Status); }
                catch (BadHttpRequestException) { return Results.BadRequest("上传请求过大或表单格式不正确，请重新选择附件。"); }
                catch (InvalidDataException) { return Results.BadRequest("上传请求过大或附件格式不正确，请重新选择附件。"); }
                catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException)
                { return Results.Problem(detail: "服务暂不可用，请刷新核对后重试。", statusCode: 503); }
            }).RequireAuthorization().WithMetadata(new RequestSizeLimitAttribute(24 * 1024 * 1024));
        }
        app.MapGet("/messages/attachments/{id:guid}", async (Guid id, string? token, bool? download,
            HttpContext http, WebStoreContext context, WebStoreForms forms, WebStoreClient client) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            try
            {
                var intent = forms.Read(token, context.Account(), "message-attachment");
                if (intent.OrderId != id) return Results.BadRequest();
                var file = await client.MessageFileAsync(id);
                WebMessageService.ValidateFile(file.FileName, file.Content.LongLength);
                if (file.Content.LongLength > 20 * 1024 * 1024) return Results.StatusCode(502);
                var mime = PreviewMime(file);
                // Never render HTML/SVG or arbitrary executable content in the site's origin.
                return Results.File(file.Content, mime ?? "application/octet-stream", download == true || mime is null ? file.FileName : null);
            }
            catch (WebWorkspaceException failure) { return Results.Problem(detail: failure.Message, statusCode: (int)failure.Status); }
            catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException)
            { return Results.StatusCode(503); }
        }).RequireAuthorization();
    }
    private static object State(WebMessageDraft draft, WebMessageService service) => new
    {
        id = draft.Id, token = service.Token(draft), version = draft.Version, url = DraftUrl(draft.Id), draft.Recipient, draft.Title, draft.Text,
        draft.Ready, draft.Sent, draft.Uncertain, draft.Error, draft.UpdatedOnUtc, draft.LastEditor, draft.LastEditSequence,
        files = draft.Attachments.Select(f => new { f.FileName, size = f.Content.LongLength })
    };
    public static string? PreviewMime(WebMessageFile file)
    {
        var data = file.Content.AsSpan(); var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension == ".pdf" && data.StartsWith("%PDF-"u8)) return "application/pdf";
        if (extension == ".png" && data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (extension is ".jpg" or ".jpeg" && data.StartsWith(new byte[] { 255, 216, 255 })) return "image/jpeg";
        if (extension == ".gif" && (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8))) return "image/gif";
        if (extension == ".webp" && data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}
