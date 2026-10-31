using eShop.ClientApp.BasketGrpcClient;
using eShop.ClientApp.Models.Basket;
using eShop.ClientApp.Services.FixUri;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using System.Text.Json;
using BasketItem = eShop.ClientApp.Models.Basket.BasketItem;
using GuestBasketEntry = eShop.ClientApp.Models.Basket.GuestBasketEntry;
using eShop.ClientApp.Services.Diagnostics;

namespace eShop.ClientApp.Services.Basket;

public class BasketService : IBasketService, IDisposable
{
    private const string GuestBasketPreferenceKey = "guest_basket";

    private readonly IFixUriService _fixUriService;
    private readonly IIdentityService _identityService;
    private readonly ISettingsService _settingsService;
    private readonly ClientErrorLogStore _errorLogStore;
    private BasketGrpcClient.Basket.BasketClient _basketClient;
    private CustomerBasket _guestBasket;

    private GrpcChannel _channel;

    public BasketService(IIdentityService identityService, ISettingsService settingsService,
        IFixUriService fixUriService)
        : this(identityService, settingsService, fixUriService, null)
    {
    }

    public BasketService(IIdentityService identityService, ISettingsService settingsService,
        IFixUriService fixUriService, ClientErrorLogStore errorLogStore)
    {
        _identityService = identityService;
        _settingsService = settingsService;
        _fixUriService = fixUriService;
        _errorLogStore = errorLogStore;
        _guestBasket = LoadGuestBasket();
    }

    public IEnumerable<BasketItem> LocalBasketItems { get; set; }

    public async Task<CustomerBasket> GetBasketAsync()
    {
        CustomerBasket basket = new();
        try
        {
            var authToken = await _identityService.GetAuthTokenAsync().ConfigureAwait(false);
            if (string.IsNullOrEmpty(authToken))
            {
                _fixUriService.FixBasketItemPictureUri(_guestBasket.Items);
                return _guestBasket;
            }
            var basketResponse = await GetBasketClient()
                .GetBasketAsync(new GetBasketRequest(), CreateAuthenticationHeaders(authToken));
            
            if (basketResponse.IsInitialized() && basketResponse.Items.Any())
            {
                foreach (var item in basketResponse.Items)
                {
                    basket.AddItemToBasket(new BasketItem {ProductId = item.ProductId, Quantity = item.Quantity});
                }
            }

            // Keep products added before sign-in and move them to the signed-in basket
            // on the first authenticated read.
            if (_guestBasket.Items.Any())
            {
                foreach (var guestItem in _guestBasket.Items)
                {
                    var existing = basket.Items.FirstOrDefault(x => x.ProductId == guestItem.ProductId);
                    if (existing is null)
                    {
                        basket.AddItemToBasket(new BasketItem
                        {
                            ProductId = guestItem.ProductId,
                            Quantity = guestItem.Quantity
                        });
                    }
                    else
                    {
                        existing.Quantity += guestItem.Quantity;
                    }
                }

                basket = await UpdateAuthenticatedBasketAsync(basket, authToken).ConfigureAwait(false);
                _guestBasket = new CustomerBasket {BuyerId = "guest"};
                SaveGuestBasket();
            }
        }
        catch (OperationCanceledException exception)
        {
            if (_errorLogStore != null) _ = _errorLogStore.AddAsync(exception, "Basket.GetBasketAsync");
            System.Diagnostics.Debug.WriteLine($"[Basket] Request canceled: {exception.Message}");
            basket = _guestBasket;
        }
        catch (Exception exception)
        {
            if (_errorLogStore != null) _ = _errorLogStore.AddAsync(exception, "Basket.GetBasketAsync");
            Console.WriteLine(exception);
            basket = null;
        }

        _fixUriService.FixBasketItemPictureUri(basket?.Items);
        return basket;
    }

    public async Task<CustomerBasket> UpdateBasketAsync(CustomerBasket customerBasket)
    {
        var authToken = await _identityService.GetAuthTokenAsync().ConfigureAwait(false);

        if (string.IsNullOrEmpty(authToken))
        {
            _guestBasket = customerBasket;
            _guestBasket.BuyerId = "guest";
            SaveGuestBasket();
            return customerBasket;
        }

        var result = await UpdateAuthenticatedBasketAsync(customerBasket, authToken).ConfigureAwait(false);

        if (result.Items.Count > 0)
        {
            customerBasket.ClearBasket();
        }

        foreach (var item in result.Items)
        {
            customerBasket.AddItemToBasket(new BasketItem {ProductId = item.ProductId, Quantity = item.Quantity});
        }

        return customerBasket;
    }

    public async Task ClearBasketAsync()
    {
        var authToken = await _identityService.GetAuthTokenAsync().ConfigureAwait(false);

        if (string.IsNullOrEmpty(authToken))
        {
            _guestBasket.ClearBasket();
            SaveGuestBasket();
            return;
        }

        await GetBasketClient().DeleteBasketAsync(new DeleteBasketRequest(), CreateAuthenticationHeaders(authToken))
            .ConfigureAwait(false);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private BasketGrpcClient.Basket.BasketClient GetBasketClient()
    {
        if (_basketClient is not null)
        {
            return _basketClient;
        }

        _channel = GrpcChannel.ForAddress(_settingsService.GatewayBasketEndpointBase);

        _basketClient = new BasketGrpcClient.Basket.BasketClient(_channel);

        return _basketClient;
    }

    private Metadata CreateAuthenticationHeaders(string token)
    {
        var headers = new Metadata();
        headers.Add("authorization", $"Bearer {token}");
        return headers;
    }

    private async Task<CustomerBasket> UpdateAuthenticatedBasketAsync(CustomerBasket customerBasket, string authToken)
    {
        var updateBasketRequest = new UpdateBasketRequest();

        updateBasketRequest.Items.Add(
            customerBasket.Items
                .Select(x => new BasketGrpcClient.BasketItem {ProductId = x.ProductId, Quantity = x.Quantity}));

        var result = await GetBasketClient()
            .UpdateBasketAsync(updateBasketRequest, CreateAuthenticationHeaders(authToken)).ConfigureAwait(false);

        var updatedBasket = new CustomerBasket {BuyerId = customerBasket.BuyerId};
        foreach (var item in result.Items)
        {
            updatedBasket.AddItemToBasket(new BasketItem {ProductId = item.ProductId, Quantity = item.Quantity});
        }

        return updatedBasket;
    }

    private static CustomerBasket LoadGuestBasket()
    {
        try
        {
            var serialized = Preferences.Get(GuestBasketPreferenceKey, string.Empty);
            if (string.IsNullOrWhiteSpace(serialized))
            {
                return new CustomerBasket {BuyerId = "guest"};
            }

            var entries = JsonSerializer.Deserialize(
                serialized,
                EShopJsonSerializerContext.Default.ListGuestBasketEntry);
            var basket = new CustomerBasket {BuyerId = "guest"};
            foreach (var entry in entries ?? [])
            {
                if (entry.ProductId > 0 && entry.Quantity > 0)
                {
                    basket.AddItemToBasket(
                        new BasketItem {ProductId = entry.ProductId, Quantity = entry.Quantity});
                }
            }

            return basket;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Basket] Unable to load guest basket: {ex}");
            return new CustomerBasket {BuyerId = "guest"};
        }
    }

    private void SaveGuestBasket()
    {
        try
        {
            var entries = _guestBasket.Items
                .Where(item => item.ProductId > 0 && item.Quantity > 0)
                .Select(item => new GuestBasketEntry(item.ProductId, item.Quantity))
                .ToList();

            Preferences.Set(
                GuestBasketPreferenceKey,
                JsonSerializer.Serialize(entries, EShopJsonSerializerContext.Default.ListGuestBasketEntry));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Basket] Unable to save guest basket: {ex}");
        }
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _channel?.Dispose();
        }
    }

    ~BasketService()
    {
        Dispose(false);
    }
}
