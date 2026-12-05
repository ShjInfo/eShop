using BarcodeScanning;
using CommunityToolkit.Maui;
#if ANDROID && MAP_AMAP
using EShop.Maui.Amap;
#endif
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Basket;
using eShop.ClientApp.Services.Catalog;
using eShop.ClientApp.Services.FixUri;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Location;
using eShop.ClientApp.Services.OpenUrl;
using eShop.ClientApp.Services.Order;
using eShop.ClientApp.Services.Images;
using eShop.ClientApp.Services.RequestProvider;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.Views;
using IdentityModel.OidcClient;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using IBrowser = IdentityModel.OidcClient.Browser.IBrowser;

namespace eShop.ClientApp;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        return MauiApp
            .CreateBuilder()
            .UseMauiApp<App>()
#if WINDOWS
            .ConfigureMauiHandlers(handlers => handlers.AddHandler<PrivateChatWindowsView, PrivateChatWindowsHandler>())
#elif ANDROID
            .ConfigureMauiHandlers(handlers => handlers.AddHandler<PrivateChatAndroidView, PrivateChatAndroidHandler>())
#endif
            .ConfigureEffects(
                effects =>
                {
                })
            .UseMauiCommunityToolkit()
            .UseBarcodeScanning()
            .ConfigureFonts(
                fonts =>
                {
                    fonts.AddFont("FontAwesomeRegular.otf", "FontAwesome-Regular");
                    fonts.AddFont("FontAwesomeSolid.otf", "FontAwesome-Solid");
                    fonts.AddFont("Montserrat-Bold.ttf", "Montserrat-Bold");
                    fonts.AddFont("Montserrat-Regular.ttf", "Montserrat-Regular");
                })
            .ConfigureEssentials(
                essentials =>
                {
                    essentials
                        .AddAppAction(AppActions.ViewProfileAction)
                        .OnAppAction(App.HandleAppActions);

#if WINDOWS
                    // MAUI Maps 的 Windows handler 使用 Azure Maps。Key 不写入仓库，
                    // 从启动进程环境变量读取；未配置时仍可编译，但 Azure Maps 无法认证。
                    var azureMapsKey = Environment.GetEnvironmentVariable("AZURE_MAPS_SUBSCRIPTION_KEY");
                    if (!string.IsNullOrWhiteSpace(azureMapsKey))
                    {
                        essentials.UseMapServiceToken(azureMapsKey);
                    }
#endif
                })
            // MAP_AMAP 下不注册官方 maps:Map 的 Handler：该分支的 MapView.Amap.xaml
            // 不使用 maps:Map，而 UseMauiMaps 在 Android 上会连带要求 Google Maps
            // 的 API_KEY 与 GMS 版本元数据，缺了会在运行时抛异常。
            // 其余平台（iOS/MacCatalyst）与 Google 构建保持原样。
#if !MAP_AMAP
            .UseMauiMaps()
#endif
            .ConfigureHandlers()
            .RegisterAppServices()
            .RegisterViewModels()
            .RegisterViews()
            .Build();
    }

    public static MauiAppBuilder ConfigureHandlers(this MauiAppBuilder mauiAppBuilder)
    {
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping(
            "BorderlessEntry",
            (handler, view) =>
            {
                if (view is not Entry entry || entry.ClassId is not ("CatalogSearchEntry" or "AuthInputEntry"))
                {
                    return;
                }

#if ANDROID
                handler.PlatformView.Background = null;
#elif IOS || MACCATALYST
                handler.PlatformView.BorderStyle = UIKit.UITextBorderStyle.None;
#elif WINDOWS
                handler.PlatformView.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
                if (entry.ClassId == "AuthInputEntry")
                {
                    handler.PlatformView.Resources["TextControlBorderThemeThickness"] = new Microsoft.UI.Xaml.Thickness(0);
                    handler.PlatformView.Resources["TextControlBorderThemeThicknessFocused"] = new Microsoft.UI.Xaml.Thickness(0);
                }
#endif
            });

#if IOS || MACCATALYST
        mauiAppBuilder.ConfigureMauiHandlers(handlers =>
        {
#if ANDROID
            handlers.AddHandler<AppShell, Platforms.Android.CatalogShellRenderer>();
#endif
            handlers.AddHandler<Microsoft.Maui.Controls.CollectionView, Microsoft.Maui.Controls.Handlers.Items2.CollectionViewHandler2>();
            handlers.AddHandler<Microsoft.Maui.Controls.CarouselView, Microsoft.Maui.Controls.Handlers.Items2.CarouselViewHandler2>();
        });
#endif

        // 高德分支：把跨平台 NativeMap 接到高德 Android MapView，
        // 并把 Activity 生命周期转发给存活的 MapView（OpenGL 控件必须转发，
        // 少调 OnResume 会白屏，少调 OnDestroy 会泄漏）。
#if ANDROID && MAP_AMAP
        mauiAppBuilder.UseAmapMap();
#endif

        return mauiAppBuilder;
    }

    public static MauiAppBuilder RegisterAppServices(this MauiAppBuilder mauiAppBuilder)
    {
#if WINDOWS
        mauiAppBuilder.Services.Replace(ServiceDescriptor.Singleton<IFontRegistrar>(services =>
            new WinUI.WindowsIconFontRegistrar(new FontRegistrar(services.GetRequiredService<IEmbeddedFontLoader>(), services))));
#endif
        mauiAppBuilder.Services.AddSingleton<eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore>();
        mauiAppBuilder.Services.AddSingleton<ILoggerProvider,eShop.ClientApp.Services.Diagnostics.ClientErrorLoggerProvider>();
        mauiAppBuilder.Logging.AddFilter<eShop.ClientApp.Services.Diagnostics.ClientErrorLoggerProvider>(null,LogLevel.Trace);
#if DEBUG && WINDOWS
        if (Views.Development.DetailScopeAcceptance.Enabled)
            mauiAppBuilder.Services.AddSingleton<ISettingsService, Views.Development.DetailScopeAcceptanceSettings>();
        else
#endif
            mauiAppBuilder.Services.AddSingleton<ISettingsService, SettingsService>();
        mauiAppBuilder.Services.AddSingleton<CustomerContext>();
        mauiAppBuilder.Services.AddSingleton<Services.Shops.ChatRealtime>();
        mauiAppBuilder.Services.AddSingleton<INavigationService, MauiNavigationService>();
        mauiAppBuilder.Services.AddSingleton<IDialogService, DialogService>();
        mauiAppBuilder.Services.AddSingleton<IUserFeedbackService, UserFeedbackService>();
        mauiAppBuilder.Services.AddSingleton<IOpenUrlService, OpenUrlService>();
        mauiAppBuilder.Services.AddSingleton<IRequestProvider>(
            sp =>
            {
                var debugHttpHandler = sp.GetKeyedService<HttpMessageHandler>("DebugHttpMessageHandler");
                return new RequestProvider(debugHttpHandler, sp.GetRequiredService<eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore>(), sp.GetRequiredService<ISettingsService>());
            });
        mauiAppBuilder.Services.AddSingleton<IIdentityService, IdentityService>(
            sp =>
            {
                var browser = sp.GetRequiredService<IBrowser>();
                var settingsService = sp.GetRequiredService<ISettingsService>();
                var debugHttpHandler = sp.GetKeyedService<HttpMessageHandler>("DebugHttpMessageHandler");
                return new IdentityService(browser, settingsService, debugHttpHandler, sp.GetRequiredService<eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore>(), sp.GetRequiredService<CustomerContext>());
            });
        mauiAppBuilder.Services.AddSingleton<IFixUriService, FixUriService>();
        mauiAppBuilder.Services.AddSingleton<ILocationService, LocationService>();
        mauiAppBuilder.Services.AddSingleton<IImagePreparationService>(
            _ => new ImagePreparationService(MediaPicker.Default));
        mauiAppBuilder.Services.AddSingleton<IMediaPicker>(_ => MediaPicker.Default);
        mauiAppBuilder.Services.AddSingleton<IShopContext, ShopContext>();
        mauiAppBuilder.Services.AddSingleton<IShopService, ShopService>();
        mauiAppBuilder.Services.AddSingleton<IGovernanceService>(sp =>
        {
            var handler = sp.GetKeyedService<HttpMessageHandler>("DebugHttpMessageHandler");
            var client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            client.Timeout = TimeSpan.FromSeconds(30);
            return new GovernanceService(client, sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<IIdentityService>());
        });
        mauiAppBuilder.Services.AddSingleton<QuotaService>();
        mauiAppBuilder.Services.AddSingleton<ShopDataExportService>(sp =>
        {
            var handler = sp.GetKeyedService<HttpMessageHandler>("DebugHttpMessageHandler");
            var client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            return new ShopDataExportService(client, sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<IIdentityService>(),
                sp.GetRequiredService<QuotaService>());
        });
        mauiAppBuilder.Services.AddTransient<DataExportView>();
        mauiAppBuilder.Services.AddTransient<eShop.ClientApp.Views.Governance.LedgerView>();
        mauiAppBuilder.Services.AddTransient<eShop.ClientApp.Views.Governance.CommitteeView>();
        mauiAppBuilder.Services.AddSingleton<ShopRegistrationService>(sp =>
        {
            var handler = sp.GetKeyedService<HttpMessageHandler>("DebugHttpMessageHandler");
            var client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            client.Timeout = TimeSpan.FromSeconds(30);
            return new ShopRegistrationService(client, sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<IIdentityService>(),
                quota: sp.GetRequiredService<QuotaService>());
        });
        mauiAppBuilder.Services.AddSingleton<IShopRegistrationService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IShopManagementService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<ICustomerManagementService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<ICustomerRoleService>(sp=>sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddTransient<PlatformCustomerRoleView>();
        mauiAppBuilder.Services.AddSingleton<IPlatformActivityService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IPlatformLogService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IPlatformMessageService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IShopInstallationService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IShopReviewOptionsService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IShopCategoryManagementService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddTransient<PlatformShopCategoryViewModel>();
        mauiAppBuilder.Services.AddTransient<PlatformShopCategoryView>();
        mauiAppBuilder.Services.AddTransient<PlatformProductListView>();
        mauiAppBuilder.Services.AddTransient<PlatformProductCategoryView>();
        mauiAppBuilder.Services.AddTransient<PlatformProductTagView>();
        mauiAppBuilder.Services.AddTransient<PlatformProductBrandView>();
        mauiAppBuilder.Services.AddSingleton<IProductTagService>(sp=>sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IShopApplicationLocationService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IShopApplicationService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IShopSupplierService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddTransient<ShopSuppliersViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopSuppliersView>();
        mauiAppBuilder.Services.AddTransient<ShopCouponsViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopPromotionsViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopPromotionsView>();
        mauiAppBuilder.Services.AddTransient<ShopCouponsView>();
        mauiAppBuilder.Services.AddTransient<ShopProductReviewsViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopProductReviewsView>();
        mauiAppBuilder.Services.AddTransient<ShopAttributeDefinitionsViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopAttributeDefinitionsView>();
        mauiAppBuilder.Services.AddTransient<ShopBundlesViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopBundlesView>();
        mauiAppBuilder.Services.AddSingleton<ICurrencySettingsService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddTransient<CurrencySettingsViewModel>();
        mauiAppBuilder.Services.AddTransient<CurrencySettingsView>();
        mauiAppBuilder.Services.AddSingleton<IShopBusinessHoursService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddTransient<ShopBusinessHoursViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopBusinessHoursView>();
        mauiAppBuilder.Services.AddSingleton<IShopLocationService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddTransient<ShopLocationViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopLocationView>();
        mauiAppBuilder.Services.AddSingleton<IShopWorkspaceService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<INearbyShopService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IMapDiscoveryService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IFeaturedProductService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddSingleton<IStoreCommerceService>(sp => sp.GetRequiredService<ShopRegistrationService>());
        mauiAppBuilder.Services.AddTransient<StoreCheckoutViewModel>();
        mauiAppBuilder.Services.AddSingleton<eShop.ClientApp.Services.Basket.CustomerCartReader>();
        mauiAppBuilder.Services.AddTransient<CustomerCartViewModel>();
        mauiAppBuilder.Services.AddTransient<StoreCheckoutView>();
        mauiAppBuilder.Services.AddTransient<ShopWorkspaceViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopOperationsViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopOperationsView>();
        mauiAppBuilder.Services.AddTransient<ShopPurchasingView>();
        mauiAppBuilder.Services.AddTransient<ShopFinanceCashflowView>();
        mauiAppBuilder.Services.AddTransient<ShopPosView>();
        mauiAppBuilder.Services.AddTransient<ShopInventoryOpeningView>();
        mauiAppBuilder.Services.AddTransient<ShopOpeningRecordsView>();
        mauiAppBuilder.Services.AddTransient<ShopOpeningManagementView>();
        mauiAppBuilder.Services.AddTransient<ShopBackupView>();
        mauiAppBuilder.Services.AddTransient<ShopServiceCostsView>();
        mauiAppBuilder.Services.AddTransient<ShopFinancialServicesView>();
        mauiAppBuilder.Services.AddTransient<FinancialAdvisorWorkspaceView>();
        mauiAppBuilder.Services.AddTransient<CommunityCaptainWorkspaceView>();
        mauiAppBuilder.Services.AddTransient<MaintenanceView>();
        mauiAppBuilder.Services.AddTransient<PlatformExpensesView>();
        mauiAppBuilder.Services.AddTransient<CommunityExpensesView>();
        mauiAppBuilder.Services.AddTransient<RepeatPurchasePage>();
        mauiAppBuilder.Services.AddTransient<TradeReminderPage>();
        mauiAppBuilder.Services.AddTransient<CommunityServiceView>();
        mauiAppBuilder.Services.AddTransient<FinancialAdvisorDirectoryView>();
        mauiAppBuilder.Services.AddTransient<LedgerRecognitionRulesPage>();
        mauiAppBuilder.Services.AddTransient<ShopPaymentQrView>();
        mauiAppBuilder.Services.AddTransient<ShopFinanceAnalysisView>();
        mauiAppBuilder.Services.AddTransient<ShopFinanceAccountingView>();
        mauiAppBuilder.Services.AddTransient<ShopFinanceVouchersView>();
        mauiAppBuilder.Services.AddTransient<ShopFinanceReportsView>();
        mauiAppBuilder.Services.AddTransient<ShopFinancePeriodCloseView>();
        mauiAppBuilder.Services.AddSingleton<Services.Help.HelpService>();
        mauiAppBuilder.Services.AddTransient<Views.Help.HelpCenterPage>();
        mauiAppBuilder.Services.AddTransient<ShopWorkspaceView>();
        mauiAppBuilder.Services.AddTransient<ShopProductMetadataViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopProductMetadataView>();

        mauiAppBuilder.Services.AddSingleton<ITheme, Theme>();

        mauiAppBuilder.Services.AddSingleton<IAppEnvironmentService, AppEnvironmentService>(
            serviceProvider =>
            {
                var requestProvider = serviceProvider.GetRequiredService<IRequestProvider>();
                var fixUriService = serviceProvider.GetRequiredService<IFixUriService>();
                var settingsService = serviceProvider.GetRequiredService<ISettingsService>();
                var identityService = serviceProvider.GetRequiredService<IIdentityService>();

                var aes =
                    new AppEnvironmentService(
                        new BasketMockService(), new BasketService(identityService, settingsService, fixUriService),
                        new CatalogMockService(), new CatalogService(settingsService, requestProvider, fixUriService, identityService),
                        new OrderMockService(), new OrderService(identityService, settingsService, requestProvider),
                        new IdentityMockService(), identityService);

                aes.UpdateDependencies(settingsService.UseMocks);
                return aes;
            });

        mauiAppBuilder.Services.AddTransient<IBrowser, MauiAuthenticationBrowser>();

#if DEBUG
        mauiAppBuilder.Services.AddKeyedSingleton<HttpMessageHandler>(
            "DebugHttpMessageHandler",
            (sp, key) =>
            {
#if ANDROID
                var handler = new Xamarin.Android.Net.AndroidMessageHandler();
                handler.ServerCertificateCustomValidationCallback = (message, cert, chain, errors) =>
                {
                    if (cert != null && cert.Issuer.Equals("CN=localhost", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    
                    return errors == System.Net.Security.SslPolicyErrors.None;
                };
                return handler;
#elif IOS || MACCATALYST
                var handler = new NSUrlSessionHandler
                {
                    TrustOverrideForUrl = (sender, url, trust) => url.StartsWith("https://localhost", StringComparison.OrdinalIgnoreCase),
                };
                return handler;
#elif WINDOWS
                return new HttpClientHandler { Proxy = new WindowsDevelopmentProxy(HttpClient.DefaultProxy) };
#else
                return null;
#endif
            });
        
        mauiAppBuilder.Logging.AddDebug();
#endif

        return mauiAppBuilder;
    }

    public static MauiAppBuilder RegisterViewModels(this MauiAppBuilder mauiAppBuilder)
    {
        mauiAppBuilder.Services.AddSingleton<MainViewModel>();
        mauiAppBuilder.Services.AddSingleton<LoginViewModel>();
        mauiAppBuilder.Services.AddSingleton<BasketViewModel>();
        mauiAppBuilder.Services.AddSingleton<CatalogViewModel>();
        mauiAppBuilder.Services.AddTransient<NotificationsViewModel>();
        mauiAppBuilder.Services.AddSingleton<ILocalMessageStore>(services =>
            LocalMessageStorePath.CreateStore(LocalMessageStorePath.Resolve(
                services.GetRequiredService<ILogger<LocalMessageStore>>())));
        mauiAppBuilder.Services.AddTransient<CatalogItemViewModel>();
        mauiAppBuilder.Services.AddSingleton<MapViewModel>();
        mauiAppBuilder.Services.AddSingleton<ProfileViewModel>();
        mauiAppBuilder.Services.AddTransient<AccountDevicesService>(sp=>
        {
            var handler=sp.GetKeyedService<HttpMessageHandler>("DebugHttpMessageHandler");
            var client=handler is null?new HttpClient():new HttpClient(handler,disposeHandler:false);
            client.Timeout=TimeSpan.FromSeconds(15);
            return new AccountDevicesService(client,sp.GetRequiredService<ISettingsService>(),sp.GetRequiredService<IIdentityService>());
        });
        mauiAppBuilder.Services.AddTransient<AccountDevicesView>();
        mauiAppBuilder.Services.AddTransient<ShopCustomerViewModel>();
        mauiAppBuilder.Services.AddSingleton(sp => new Services.PersonalLedger.LedgerSyncService(
            sp.GetRequiredService<Services.Identity.CustomerContext>(), sp.GetRequiredService<Services.AppEnvironment.IAppEnvironmentService>(),
            sp.GetRequiredService<Services.Settings.ISettingsService>(), sp.GetKeyedService<HttpMessageHandler>("DebugHttpMessageHandler")));
        mauiAppBuilder.Services.AddTransient<RegistrationViewModel>();

        mauiAppBuilder.Services.AddTransient<CheckoutViewModel>();
        mauiAppBuilder.Services.AddTransient<OrderDetailViewModel>();
        mauiAppBuilder.Services.AddTransient<MyOrdersViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopManagementViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopRegistrationViewModel>();
        mauiAppBuilder.Services.AddTransient<PlatformShopListViewModel>();
        mauiAppBuilder.Services.AddTransient<PlatformCustomerListViewModel>();
        mauiAppBuilder.Services.AddTransient<PlatformCustomerListView>();
        mauiAppBuilder.Services.AddTransient<PlatformActivityListViewModel>();
        mauiAppBuilder.Services.AddTransient<PlatformActivityListView>();
        mauiAppBuilder.Services.AddTransient<PlatformLogListViewModel>();
        mauiAppBuilder.Services.AddTransient<PlatformLogListView>();
        mauiAppBuilder.Services.AddTransient<PlatformShopDetailViewModel>();
        mauiAppBuilder.Services.AddTransient<PlatformShopListView>();
        mauiAppBuilder.Services.AddTransient<PlatformShopDetailView>();
        mauiAppBuilder.Services.AddTransient<ShopApplicationViewModel>();
        mauiAppBuilder.Services.AddSingleton<ShopApplicationStatusViewModel>();
        mauiAppBuilder.Services.AddTransient<ShopApplicationReviewViewModel>();
        mauiAppBuilder.Services.AddTransient<ProductManagementViewModel>();
        mauiAppBuilder.Services.AddTransient<ProductEditorViewModel>();
        mauiAppBuilder.Services.AddTransient<SettingsViewModel>();
        mauiAppBuilder.Services.AddTransient<FeedbackOverlayViewModel>();

        return mauiAppBuilder;
    }

    public static MauiAppBuilder RegisterViews(this MauiAppBuilder mauiAppBuilder)
    {
        mauiAppBuilder.Services.AddTransient<BasketView>();
        mauiAppBuilder.Services.AddTransient<CustomerCartPage>();
        mauiAppBuilder.Services.AddTransient<CatalogView>();
        mauiAppBuilder.Services.AddTransient<CatalogItemView>();
        mauiAppBuilder.Services.AddTransient<ShopCatalogItemView>();
        mauiAppBuilder.Services.AddTransient<CheckoutView>();
        mauiAppBuilder.Services.AddTransient<FiltersView>();
        mauiAppBuilder.Services.AddTransient<LoginView>();
        mauiAppBuilder.Services.AddTransient<NotificationsView>();
        mauiAppBuilder.Services.AddTransient<OrderDetailView>();
        mauiAppBuilder.Services.AddTransient<MyOrdersView>();
        mauiAppBuilder.Services.AddTransient<eShop.ClientApp.Services.Pos.IPosMemberCheckoutService,eShop.ClientApp.Services.Pos.PosMemberCheckoutService>();
        mauiAppBuilder.Services.AddTransient<ShopManagementView>();
        mauiAppBuilder.Services.AddTransient<ShopApplicationView>();
        mauiAppBuilder.Services.AddTransient<ShopApplicationResultView>();
        mauiAppBuilder.Services.AddTransient<ShopApplicationReviewView>();
        mauiAppBuilder.Services.AddTransient<ShopAgreementAdminView>();
        mauiAppBuilder.Services.AddTransient<MessageSettingsView>();
        mauiAppBuilder.Services.AddTransient<PlatformFestivalView>();
        mauiAppBuilder.Services.AddTransient<ShopRegistrationView>();
        mauiAppBuilder.Services.AddTransient<ProductManagementView>();
        mauiAppBuilder.Services.AddTransient<ProductEditorView>();
        // MapView 在两个分支下类名与构造函数签名完全一致，
        // 由 csproj 按 UseAmapMap 决定编译哪份 XAML，此处注册代码无需区分。
        mauiAppBuilder.Services.AddTransient<MapView>();
        mauiAppBuilder.Services.AddTransient<ProfileView>();
        mauiAppBuilder.Services.AddSingleton<eShop.ClientApp.Services.Updates.AppUpdateService>();
        mauiAppBuilder.Services.AddTransient<SettingsView>();
        mauiAppBuilder.Services.AddTransient<RegistrationView>();
        mauiAppBuilder.Services.AddTransient<AdminView>();
        mauiAppBuilder.Services.AddTransient<ShopBusinessHomeView>();
        mauiAppBuilder.Services.AddTransient<FilterConfigurationViewModel>();
        mauiAppBuilder.Services.AddTransient<AppShell>();

        return mauiAppBuilder;
    }
}
