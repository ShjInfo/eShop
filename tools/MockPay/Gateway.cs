using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using eShop.Shop.API;

namespace MockPay;

internal sealed record CreatePayment(long ShopId, Guid ShopKey, Guid OrderKey, decimal Amount, string CurrencyCode,
    DateTimeOffset? ExpiresAt = null);
internal sealed record RefundPayment(Guid RefundId, decimal Amount, Guid? ReturnKey = null);
internal sealed record DeliveryOptions(int Delay, int Copies, string Fault)
{
    public static readonly DeliveryOptions Default = new(0, 1, "");

    public static bool TryRead(IFormCollection form, out DeliveryOptions options)
    {
        var fault = form["fault"].ToString();
        var valid = int.TryParse(form["delay"], out var delay) && delay is >= 0 and <= 900;
        valid &= int.TryParse(form["copies"], out var copies) && copies is >= 1 and <= 2;
        options = new(delay, copies, fault);
        return valid && fault is "" or "signature" or "amount" or "currency" or "order";
    }
}

internal sealed class Gateway(GatewaySettings settings, HttpClient client, ILogger<Gateway> log) : BackgroundService
{
    private static readonly int[] RetryDelays = [1, 5, 30];
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Payment> payments = [];
    private readonly Dictionary<(long, Guid), Payment> orders = [];
    private readonly Dictionary<Guid, Callback> events = [];
    private readonly PriorityQueue<Delivery, DateTimeOffset> queue = new();

    public IResult Create(CreatePayment input)
    {
        if (!settings.Secrets.ContainsKey(input.ShopId) || input.ShopKey == Guid.Empty || input.OrderKey == Guid.Empty ||
            !Money(input.Amount) || input.CurrencyCode != "CNY")
            return Results.BadRequest("Invalid shop, order, CNY amount or expiry.");

        lock (gate)
        {
            if (orders.TryGetValue((input.ShopId, input.OrderKey), out var prior))
                return prior.Input == input ? Results.Ok(Snapshot(prior)) : Results.Conflict("Order details differ.");
            if (input.ExpiresAt <= DateTimeOffset.UtcNow)
                return Results.BadRequest("Expiry must be in the future.");
            var payment = new Payment(input);
            payments.Add(payment.Id, payment);
            orders.Add((input.ShopId, input.OrderKey), payment);
            return Results.Created($"/api/payments/{payment.Id}", Snapshot(payment));
        }
    }

    public IResult Read(Guid id)
    {
        lock (gate) return payments.TryGetValue(id, out var payment) ? Results.Ok(Snapshot(payment)) : Results.NotFound();
    }

    public IResult Confirm(Guid id, string outcome, DeliveryOptions options)
    {
        lock (gate)
        {
            if (!payments.TryGetValue(id, out var payment)) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            Expire(payment, now);
            if (payment.Status != "pending" && !(payment.Status == "expired" && outcome == "success"))
                return Results.Conflict("Payment already confirmed.");

            switch (outcome)
            {
                case "success":
                    payment.PaidAt = now;
                    payment.Status = "paid";
                    AddPaymentEvent(payment, "succeeded", now, options);
                    break;
                case "fail":
                    SetUnpaid(payment, "failed", now, options);
                    break;
                case "cancel":
                    SetUnpaid(payment, "canceled", now, options);
                    break;
                case "timeout":
                    SetUnpaid(payment, "expired", now, options);
                    break;
                default:
                    return Results.BadRequest("Invalid payment outcome.");
            }

            return Results.Redirect($"/pay/{id}");
        }
    }

    public IResult Refund(Guid id, RefundPayment refund,long? authorizedShop=null)
    {
        if (refund.RefundId == Guid.Empty || refund.ReturnKey == Guid.Empty || !Money(refund.Amount))
            return Results.BadRequest("Invalid refund.");
        lock (gate)
        {
            if (!payments.TryGetValue(id, out var payment)) return Results.NotFound();
            if (authorizedShop is not null&&payment.Input.ShopId!=authorizedShop) return Results.NotFound();
            if (payment.Refunds.TryGetValue(refund.RefundId, out var prior))
            {
                if(prior.Request!=refund)return Results.Conflict("Refund details differ.");
                var existing=events[prior.EventId];
                if(!existing.Delivered)Schedule(existing,DeliveryOptions.Default,false);
                return Results.Ok(new { eventId = prior.EventId });
            }
            if (payment.PaidAt is not { } paid || payment.PlatformStatus != "Applied" ||
                refund.Amount > payment.Input.Amount - payment.Refunded)
                return Results.Conflict("Payment must be applied and the refund cannot exceed the remaining amount.");
            var input = payment.Input;
            var callback = new ShopRefundConfirmation(refund.RefundId, input.ShopKey, input.OrderKey, refund.ReturnKey,
                refund.Amount, input.Amount, input.CurrencyCode, "Succeeded", paid, DateTimeOffset.UtcNow);
            var callbackId = AddEvent(payment, "refund.succeeded", "refunds", callback, DeliveryOptions.Default);
            payment.Refunds.Add(refund.RefundId, (refund, callbackId));
            payment.Refunded += refund.Amount;
            payment.Status = payment.Refunded == input.Amount ? "refunded" : "partially_refunded";
            return Results.Accepted(value: new { eventId = callbackId });
        }
    }

    public IResult Replay(Guid id, DeliveryOptions options, bool stale)
    {
        if (options.Fault is not ("" or "signature")) return Results.BadRequest("Replay preserves the signed event body.");
        lock (gate)
        {
            if (!events.TryGetValue(id, out var callback)) return Results.NotFound();
            Schedule(callback, options, stale);
        }
        return Results.Redirect("/admin");
    }

    public IResult Cashier(Guid id, string token)
    {
        lock (gate)
        {
            if (!payments.TryGetValue(id, out var payment)) return Results.NotFound();
            Expire(payment, DateTimeOffset.UtcNow);
            var controls = payment.Status switch
            {
                "pending" => """
                    <button name="outcome" value="success">Success</button>
                    <button name="outcome" value="fail">Fail</button>
                    <button name="outcome" value="cancel">Cancel</button>
                    <button name="outcome" value="timeout">Timeout</button>
                    """,
                "expired" => """<button name="outcome" value="success">Simulate late success</button>""",
                _ => ""
            };
            return Page("Cashier", $"""
                <p>Order <code>{payment.Input.OrderKey}</code></p>
                <p>{payment.Input.Amount} {payment.Input.CurrencyCode} · {payment.Status}</p>
                <form method="post" action="/pay/{id}/confirm">{AntiForgery(token)}{DeliveryControls(true)}{controls}</form>
                """);
        }
    }

    public IResult Admin(string token)
    {
        lock (gate)
        {
            var rows = events.Values.Reverse().Select(e =>
            {
                var history = string.Join("<br>", e.Attempts.Select(Encode));
                var operations = $"""
                    <form method="post" action="/admin/events/{e.Id}/replay">
                      {AntiForgery(token)}{DeliveryControls(false)}
                      <label><input name="stale" type="checkbox"> Stale timestamp</label><button>Replay</button>
                    </form>
                    """;
                return $"<tr><td>{e.Kind}<br><code>{e.Id}</code></td><td><a href='/pay/{e.Payment.Id}'>{e.Payment.Input.OrderKey}</a></td><td>{history}</td><td>{operations}</td></tr>";
            });
            return Page("Event log", "<table><tr><th>Event</th><th>Order</th><th>Attempts (UTC)</th><th>Delivery</th></tr>" +
                string.Concat(rows) + "</table>");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            Delivery? delivery = null;
            lock (gate)
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var payment in payments.Values) Expire(payment, now);
                if (queue.TryPeek(out _, out var due) && due <= now)
                    delivery = queue.Dequeue();
            }

            if (delivery is not null) await DeliverAsync(delivery, stoppingToken);
        }
    }

    private async Task DeliverAsync(Delivery delivery, CancellationToken ct)
    {
        var callback = delivery.Event;
        var path = callback.Path;
        var secret = settings.Secrets[callback.Payment.Input.ShopId];
        var sentAt = DateTimeOffset.UtcNow;
        var timestamp = (delivery.Stale ? sentAt.AddMinutes(-6) : sentAt).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var body = callback.Body;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(settings.CallbackOrigin, path))
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var refund = callback.Kind == "refund.succeeded";
        var signed = refund ? ShopRefundSignature.Sign(secret, timestamp, path, body) :
            ShopRefundSignature.SignPayload("shop-stock-payment-v1", secret, timestamp, path, body);
        var envelopeSignature = PaymentWebhookSignature.Sign(secret, timestamp, nonce, body);
        if (delivery.BadSignature)
        {
            signed[0] ^= 1;
            envelopeSignature[0] ^= 1;
        }
        request.Headers.Add(refund ? ShopRefundSignature.SignatureHeader : "X-Stock-Payment-Signature", Convert.ToHexString(signed));
        request.Headers.Add(refund ? ShopRefundSignature.TimestampHeader : "X-Stock-Payment-Timestamp", timestamp);
        request.Headers.Add("X-MockPay-Signature", Convert.ToHexString(envelopeSignature));
        request.Headers.Add("X-MockPay-Timestamp", timestamp);
        request.Headers.Add("X-MockPay-Nonce", nonce);
        request.Headers.Add("X-MockPay-Event-Id", callback.Id.ToString());
        request.Headers.Add(PaymentWebhookSignature.Signature, Convert.ToHexString(envelopeSignature));
        request.Headers.Add(PaymentWebhookSignature.Timestamp, timestamp);
        request.Headers.Add(PaymentWebhookSignature.Nonce, nonce);
        request.Headers.Add(PaymentWebhookSignature.EventId, callback.Id.ToString());

        var success = false;
        string outcome;
        string? platformStatus = null;
        try
        {
            using var response = await client.SendAsync(request, ct);
            success = response.IsSuccessStatusCode;
            outcome = $"HTTP {(int)response.StatusCode}";
            if (success && !refund)
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if (json.RootElement.TryGetProperty("status", out var value))
                    platformStatus = value.GetString();
            }
        }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            outcome = error.GetType().Name;
        }

        lock (gate)
        {
            callback.Attempts.Add($"{sentAt:HH:mm:ss} attempt {delivery.Attempt + 1} · {outcome} {platformStatus}");
            callback.Delivered |= success;
            if (platformStatus is "Applied" or "RefundRequired" ||
                (callback.Payment.PaidAt is null && platformStatus is "failed" or "canceled" or "expired"))
                callback.Payment.PlatformStatus = platformStatus;
            if (!success && delivery.Attempt < settings.RetryCount)
                queue.Enqueue(delivery with { Attempt = delivery.Attempt + 1 },
                    DateTimeOffset.UtcNow.AddSeconds(RetryDelays[delivery.Attempt]));
        }
        log.LogInformation("Event {EventId} {EventKind} attempt {Attempt} at {SentAt:O}: {Outcome} {PlatformStatus}",
            callback.Id, callback.Kind, delivery.Attempt + 1, sentAt, outcome, platformStatus);
    }

    private object Snapshot(Payment payment)
    {
        Expire(payment, DateTimeOffset.UtcNow);
        return new { paymentId = payment.Id, payUrl = new Uri(settings.BaseUrl, $"/pay/{payment.Id}"),
            payment.Status, payment.PlatformStatus, payment.Input.OrderKey, payment.Input.Amount,
            payment.Input.CurrencyCode, payment.ExpiresAt, refundedAmount = payment.Refunded };
    }

    private void Expire(Payment payment, DateTimeOffset now)
    {
        if (payment.Status == "pending" && payment.ExpiresAt <= now)
            SetUnpaid(payment, "expired", now, DeliveryOptions.Default);
    }

    private void SetUnpaid(Payment payment, string status, DateTimeOffset now, DeliveryOptions options)
    {
        payment.Status = status;
        AddPaymentEvent(payment, status, now, options);
    }

    private void AddPaymentEvent(Payment payment, string outcome, DateTimeOffset now, DeliveryOptions options)
    {
        var input = payment.Input;
        AddEvent(payment, $"payment.{outcome}", "stock-payments", new
        {
            paymentKey = payment.Id,
            input.ShopKey,
            orderKey = options.Fault == "order" ? Guid.NewGuid() : input.OrderKey,
            currencyCode = options.Fault == "currency" ? "USD" : input.CurrencyCode,
            amount = options.Fault == "amount" ? input.Amount + 1 : input.Amount,
            paidAt = now,
            isSimulated = true,
            outcome
        }, options);
    }

    private Guid AddEvent(Payment payment, string kind, string endpoint, object data, DeliveryOptions options)
    {
        var path = $"/api/hosted-shops/{payment.Input.ShopId}/api/shop/{endpoint}/callback";
        var id = Guid.NewGuid();
        var body = JsonSerializer.SerializeToNode(data, ShopRefundSignature.Json)!.AsObject();
        body.Add("eventId", JsonValue.Create(id));
        var callback = new Callback(id, payment, kind, path, JsonSerializer.SerializeToUtf8Bytes(body, ShopRefundSignature.Json));
        events.Add(callback.Id, callback);
        Schedule(callback, options, false);
        return callback.Id;
    }

    private void Schedule(Callback callback, DeliveryOptions options, bool stale)
    {
        var due = DateTimeOffset.UtcNow.AddSeconds(options.Delay);
        for (var copy = 0; copy < options.Copies; copy++)
            queue.Enqueue(new Delivery(callback, options.Fault == "signature", stale, 0), due.AddMilliseconds(copy));
    }

    private static bool Money(decimal amount) => amount > 0 && amount < 100_000_000_000_000m && decimal.Round(amount, 4) == amount;
    private static string Encode(string text) => WebUtility.HtmlEncode(text);
    private static string AntiForgery(string token) => $"""<input type="hidden" name="__RequestVerificationToken" value="{token}">""";
    private static string DeliveryControls(bool includePayloadFaults) => $"""
        <label>Delay (s) <input name="delay" type="number" min="0" max="900" value="0"></label>
        <label>Copies <select name="copies"><option>1</option><option>2</option></select></label>
        <label>Fault <select name="fault"><option value="">None</option><option value="signature">Bad signature</option>
        {(includePayloadFaults ? """<option value="amount">Amount</option><option value="currency">Currency</option><option value="order">Order</option>""" : "")}
        </select></label>
        """;
    private static IResult Page(string title, string html) => Results.Content($$"""
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>MockPay · {{title}}</title>
        <style>
        body{font:16px system-ui;margin:3rem auto;padding:0 1rem;max-width:1050px;color:#17232e;background:#f4f7fa}
        main{background:white;border:1px solid #c7d4df;border-radius:12px;padding:20px}
        label,button{display:inline-block;margin:0.3rem} input[type=number]{width:5em}
        td,th{padding:.7rem;border-bottom:1px solid #c7d4df;text-align:left}
        </style><main><nav><a href="/admin">MockPay admin</a></nav><h1>{{title}}</h1>{{html}}</main></html>
        """, "text/html; charset=utf-8");

    private sealed class Payment(CreatePayment input)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public CreatePayment Input { get; } = input;
        public DateTimeOffset ExpiresAt { get; } = input.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(15);
        public string Status { get; set; } = "pending";
        public DateTimeOffset? PaidAt { get; set; }
        public string? PlatformStatus { get; set; }
        public decimal Refunded { get; set; }
        public Dictionary<Guid, (RefundPayment Request, Guid EventId)> Refunds { get; } = [];
    }

    private sealed record Callback(Guid Id, Payment Payment, string Kind, string Path, byte[] Body)
    {
        public List<string> Attempts { get; } = [];
        public bool Delivered { get; set; }
    }
    private sealed record Delivery(Callback Event, bool BadSignature, bool Stale, int Attempt);
}
