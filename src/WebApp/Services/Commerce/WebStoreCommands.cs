using System.Globalization;
using System.Net;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.Services.Commerce;

public sealed class WebStoreCommands(WebStoreContext context, WebStoreClient client, WebStoreForms forms)
{
    private static void Require(bool condition, string message)
    { if (!condition) throw new WebWorkspaceException(HttpStatusCode.Conflict, message); }

    public async Task AddProductAsync(WebProductInput input, int? productShop = null)
    {
        input.Options ??= [];
        var scope = productShop.HasValue ? await context.ForProductAsync(productShop.Value) : await context.RequireAsync();
        var intent = forms.Read(input.Token, scope, "product");
        Require(input.Quantity is >= 1 and <= 999, "请输入 1 至 999 的购买数量。");
        var product = await client.ProductAsync(scope.ShopId, intent.ProductId);
        Require(product.ProductKey == intent.ProductKey && product.Published, "商品已变化或下架，请重新打开商品。");
        var groups = (product.Variants?.Values ?? []).GroupBy(v => v.Attribute, StringComparer.OrdinalIgnoreCase).ToArray();
        var ids = new List<Guid>();
        for (var index = 0; index < groups.Length; index++)
        {
            input.Options.TryGetValue(index.ToString(CultureInfo.InvariantCulture), out var text);
            var id = string.IsNullOrWhiteSpace(text) ? Guid.Empty : Guid.TryParse(text, out var parsed) ? parsed : throw new WebWorkspaceException(HttpStatusCode.BadRequest, "所选商品规格无效。");
            Require(id != Guid.Empty || !groups[index].Any(v => v.Required), $"请选择必填规格「{groups[index].Key}」。");
            Require(id == Guid.Empty || groups[index].Any(v => v.Id == id), "所选商品规格已变化，请重新选择。");
            if (id != Guid.Empty) ids.Add(id);
        }
        var selected = ids.Order().ToArray();
        var cart = await client.CartAsync(scope.ShopId);
        Require(cart.Revision == intent.Revision, "购物车已变化，请刷新商品页面后重新加入。");
        var existing = cart.Items.FirstOrDefault(line => line.BundleId is null && line.ProductId == product.Id && line.AttributeValueIds.Order().SequenceEqual(selected));
        var quantity = (existing?.Quantity ?? 0) + input.Quantity;
        Require(quantity <= 999, "同一规格的购买数量最多为 999。");
        await client.ChangeAsync(scope.ShopId, new StoreCartChange(product.Id, quantity, intent.Revision) { AttributeValueIds = selected });
    }

    public async Task SaveProductReviewAsync(WebProductReviewInput input,int shop,int productId)
    {
        var scope=await context.ForProductAsync(shop);
        var intent=forms.Read(input.Token,scope,"product-review");
        Require(intent.ProductId==productId,"评价的商品已变化，请重新打开详情。");
        var product=await client.ProductAsync(shop,productId);
        Require(product.ProductKey==intent.ProductKey&&product.Published,"商品已变化或下架，请重新打开详情。");
        await client.SaveProductReviewAsync(shop,productId,new(input.Comment,input.Rating));
    }

    public async Task AddBundleAsync(WebProductInput input)
    {
        var scope = await context.RequireAsync();
        var intent = forms.Read(input.Token, scope, "bundle");
        var id = intent.Lines?.SingleOrDefault()?.BundleId;
        Require(id.HasValue && input.Quantity is >= 1 and <= 999, "请选择有效的组合及购买数量。");
        var bundle = (await client.BundlesAsync(scope.ShopId)).SingleOrDefault(row => row.Id == id);
        Require(bundle?.CanPurchase == true, "组合已下架或库存不足，请重新选择。");
        var cart = await client.CartAsync(scope.ShopId);
        Require(cart.Revision == intent.Revision, "购物车已变化，请刷新组合页面后重新加入。");
        var quantity = (cart.Items.FirstOrDefault(row => row.BundleId == id)?.Quantity ?? 0) + input.Quantity;
        Require(quantity <= 999, "同一组合的购买数量最多为 999。");
        await client.ChangeAsync(scope.ShopId, new StoreCartChange(0, quantity, intent.Revision) { BundleId = id });
    }

    public async Task ChangeCartAsync(WebCartInput input,int? cartShop=null)
    {
        input.Quantities ??= [];
        var scope = cartShop.HasValue?await context.ForProductAsync(cartShop.Value):await context.RequireAsync();
        var intent = forms.Read(input.Token, scope, "cart");
        if (input.Action is "coupon" or "remove-coupon")
        {
            await client.CouponAsync(scope.ShopId, new StoreCouponChange(input.Action == "remove-coupon" ? null : input.CouponCode?.Trim(), intent.Revision));
            return;
        }
        var parts = (input.Action ?? "").Split(':');
        Require(parts.Length == 2 && parts[0] is "update" or "remove", "请选择有效的购物车操作。");
        Require(int.TryParse(parts[1], out var index) && index >= 0 && index < (intent.Lines?.Length ?? 0), "购物车条目已变化，请刷新。");
        var line = intent.Lines![index];
        var quantity = parts[0] == "remove" ? 0 : index < input.Quantities.Count &&
            int.TryParse(input.Quantities[index], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedQuantity) ? parsedQuantity : -1;
        Require(quantity is >= 0 and <= 999, "数量须为 0 至 999；0 表示移除。");
        await client.ChangeAsync(scope.ShopId, new StoreCartChange(line.ProductId, quantity, intent.Revision)
        { BundleId = line.BundleId, AttributeValueIds = line.AttributeValueIds });
    }

    public async Task<string> ReviewCheckoutAsync(WebCheckoutInput input,int? checkoutShop=null)
    {
        var scope = checkoutShop.HasValue?await context.ForProductAsync(checkoutShop.Value):await context.RequireAsync();
        var intent = forms.Read(input.Token, scope, "checkout");
        var cart = await client.CartAsync(scope.ShopId);
        Require(cart.Revision == intent.Revision, "购物车已变化，请返回购物车核对最新清单。");
        Require(cart.CanCheckout, "购物车为空，或商品、库存、优惠发生变化，请返回购物车核对。");
        if (!input.Pickup && !string.IsNullOrWhiteSpace(input.SavedAddress))
        {
            Require(Guid.TryParse(input.SavedAddress, out var id), "请选择有效的收货地址。");
            var saved = (await client.AddressesAsync()).SingleOrDefault(address => address.Id == id);
            Require(saved is not null, "收货地址已变化，请重新选择或手工填写。");
            input.Recipient = saved!.RecipientName;
            input.Phone = saved.Phone;
            input.Address = saved.FullAddress;
        }
        if (!input.Pickup)
        {
            Require(!string.IsNullOrWhiteSpace(input.Recipient) && input.Recipient.Trim().Length <= 100, "请填写收件人，最多 100 字。");
            Require(!string.IsNullOrWhiteSpace(input.Phone) && input.Phone.Trim().Length <= 50, "请填写联系电话，最多 50 位。");
            Require(!string.IsNullOrWhiteSpace(input.Address) && input.Address.Trim().Length <= 1000, "请填写完整收货地址，最多 1000 字。");
        }
        string? pickupCode = null;
        if (input.Pickup)
        {
            Require(cart.HasPaymentCashier && !string.IsNullOrWhiteSpace(input.PickupEntryCode), "到店自提须先提供本店入口码，且店铺已配置收银台。");
            pickupCode = (await client.ValidatePickupAsync(scope.ShopId, new StorePickupEntry(input.PickupEntryCode!))).Code;
        }
        var grant = string.IsNullOrWhiteSpace(input.GrantCode) ? null : input.GrantCode.Trim();
        var discount = grant is null ? 0 : await client.GrantQuoteAsync(scope.ShopId, new StoreTaskCouponQuote(grant, cart.Revision));
        var chargeable = cart.Total - discount;
        var points = 0L;
        if (!string.IsNullOrWhiteSpace(input.Points))
        {
            Require(long.TryParse(input.Points, NumberStyles.None, CultureInfo.InvariantCulture, out points) && points >= 0
                && (points == 0 || cart.CurrencyCode == "CNY" && points / 100m < chargeable), "请输入有效积分数。每 100 分抵 1 元，仅限 CNY，须保留正数待付款金额。");
        }
        var request = new StoreCheckoutRequest(Guid.NewGuid(), cart.Revision, chargeable - points / 100m,
            new StoreShippingAddress(input.Recipient?.Trim() ?? "", input.Phone?.Trim() ?? "", input.Address?.Trim() ?? ""))
        { ExpectedQuote = cart.Quote, RedeemPoints = points, GrantCode = grant, Pickup = input.Pickup, PickupEntryCode = pickupCode };
        return forms.Protect(scope, "confirm-checkout", checkout: request, currency: cart.CurrencyCode);
    }

    public async Task<StoreOrder> SubmitCheckoutAsync(string token,int? checkoutShop=null)
    {
        var scope = checkoutShop.HasValue?await context.ForProductAsync(checkoutShop.Value):await context.RequireAsync();
        var intent = forms.Read(token, scope, "confirm-checkout");
        // The exact reviewed payload survives retries, including address, quote, points and request ID.
        // Do not reject retries on the current cart revision: a previous successful request may have emptied it.
        if (intent.Checkout is not { } request) throw new WebWorkspaceException(HttpStatusCode.BadRequest, "请先核对下单信息。");
        return await client.CheckoutAsync(scope.ShopId, request);
    }

    public async Task<StoreOrder> OrderActionAsync(WebOrderInput input,int? orderShop=null)
    {
        var scope = orderShop.HasValue?await context.ForOrderAsync(orderShop.Value):await context.RequireAsync(allowHistory: true);
        var intent = forms.Read(input.Token, scope, "order");
        var order = (await client.OrdersAsync(scope.ShopId)).SingleOrDefault(row => row.RequestId == intent.OrderId)
            ?? throw new WebWorkspaceException(HttpStatusCode.NotFound, "本店订单不存在或不属于当前账号。");
        if (input.Action == "payment")
        {
            Require(order.CanResumePayment, "当前订单不能继续付款，请刷新核对。");
            return await client.ResumeAsync(scope.ShopId, order.RequestId);
        }
        Require(input.ConfirmCancel, "请先确认本次取消操作。");
        if (input.Action == "cancel")
        {
            Require(order.CanCancel, "当前订单状态不能取消，请刷新核对。");
            return await client.CancelAsync(scope.ShopId, order.RequestId);
        }
        if (input.Action == "cancel-pickup")
        {
            Require(order.CanCancelPickup, "当前自提订单不能申请取消，请刷新核对。");
            return await client.CancelPickupAsync(scope.ShopId, order.RequestId);
        }
        throw new WebWorkspaceException(HttpStatusCode.BadRequest, "请选择有效的订单操作。");
    }

    public static string? PaymentLink(StoreOrder order) => order.CanResumePayment && Uri.TryCreate(order.PayUrl, UriKind.Absolute, out var uri)
        && string.IsNullOrEmpty(uri.UserInfo) && (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) ? uri.AbsoluteUri : null;
}
