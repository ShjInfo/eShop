using System.Net.Http.Headers;
using MimeKit;
using MailKit.Security;

namespace eShop.Identity.API.Services;

public interface IContactCodeDelivery
{
    bool IsConfigured(string channel);
    Task SendAsync(string channel,string destination,string purpose,string code,CancellationToken ct);
}

public sealed class ContactCodeDelivery(IConfiguration configuration,IHttpClientFactory clients):IContactCodeDelivery
{
    public bool IsConfigured(string channel)=>channel switch
    {
        "email"=>!string.IsNullOrWhiteSpace(configuration["RecoveryDelivery:Email:Host"])
            &&MailboxAddress.TryParse(configuration["RecoveryDelivery:Email:From"],out _),
        "sms"=>Uri.TryCreate(configuration["RecoveryDelivery:Sms:Endpoint"],UriKind.Absolute,out var endpoint)&&endpoint.Scheme=="https"&&string.IsNullOrEmpty(endpoint.UserInfo),
        _=>false
    };

    public async Task SendAsync(string channel,string destination,string purpose,string code,CancellationToken ct)
    {
        if(!IsConfigured(channel))throw new PasswordResetException(503,"所选验证码发送服务尚未配置，请稍后重试或联系管理员。");
        var text=$"您的街商汇{(purpose=="recovery"?"密码找回":"联系方式验证")}验证码为 {code}，10 分钟内有效。请勿向他人提供验证码。如非本人操作，请忽略。";
        if(channel=="email")
        {
            var message=new MimeMessage();
            message.From.Add(MailboxAddress.Parse(configuration["RecoveryDelivery:Email:From"]));
            message.To.Add(MailboxAddress.Parse(destination));message.Subject="街商汇验证码";
            message.Body=new TextPart("plain"){Text=text};
            using var smtp=new MailKit.Net.Smtp.SmtpClient();
            var port=configuration.GetValue("RecoveryDelivery:Email:Port",587);
            await smtp.ConnectAsync(configuration["RecoveryDelivery:Email:Host"],port,
                port==465?SecureSocketOptions.SslOnConnect:SecureSocketOptions.StartTls,ct);
            if(!string.IsNullOrWhiteSpace(configuration["RecoveryDelivery:Email:UserName"]))
                await smtp.AuthenticateAsync(configuration["RecoveryDelivery:Email:UserName"],configuration["RecoveryDelivery:Email:Password"],ct);
            await smtp.SendAsync(message,ct);await smtp.DisconnectAsync(true,ct);
        }
        else
        {
            // Operator-configured HTTPS gateway, never a caller-supplied destination URL.
            using var request=new HttpRequestMessage(HttpMethod.Post,configuration["RecoveryDelivery:Sms:Endpoint"])
                {Content=JsonContent.Create(new{to=destination,message=text,purpose,code})};
            if(configuration["RecoveryDelivery:Sms:ApiKey"] is {} key&&!string.IsNullOrWhiteSpace(key))request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
            using var client=clients.CreateClient("ContactCodeDelivery");
            using var response=await client.SendAsync(request,ct);
            if(!response.IsSuccessStatusCode)throw new HttpRequestException("验证码网关未确认发送成功。");
        }
    }
}
