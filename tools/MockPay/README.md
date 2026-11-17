# MockPay

Standalone development gateway. The project is outside the application solution and is marked non-publishable. Startup rejects Production, non-loopback URLs and missing shop secrets. The gateway keeps payments, refund requests and delivery attempts in memory. Restarting it clears the data.

## Local run

Generate one test secret and give it to the isolated hosted shop as `StockPayments__ShopSecret` and `RefundCallbacks__ShopSecret`. Set the same secret in this process. Use the actual hosted shop HTTP origin and keep the values in the development shell.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:MockPay__BaseUrl = 'http://127.0.0.1:5680'
$env:MockPay__CallbackOrigin = 'http://127.0.0.1:5670'
$env:MockPay__Secret = $testShopSecret
dotnet run --project tools/MockPay --no-launch-profile
```

For more than one shop, set `MockPay__Shops__<shopId>` for each shop. The hosted receiver must be configured with the corresponding test secret. `MockPay__RetryCount` defaults to three, using delays of 1, 5 and 30 seconds after failed attempts.

- After creating an order through the existing hosted checkout, POST JSON to `/api/payments` with `shopId`, `shopKey`, `orderKey`, `amount`, `currencyCode` (CNY), and optionally `expiresAt` (UTC). Open the returned `payUrl`. The same shop/order and identical request return the existing payment. Altered details return 409.
- Use the cashier to confirm success, failure, cancellation or timeout. The success control also supports a late payment after expiry. Inspect the platform response in `GET /api/payments/{paymentId}`.
- POST to `/api/payments/{paymentId}/refunds` with `refundId`, `amount`, and optional `returnKey` for a posted return. Cumulative refunds are capped at the payment amount. On the existing refund receiver a full unshipped refund reverses deducted stock; a shipped refund must reference the posted return.
- Visit `/admin` to view attempts or replay a callback. Delay events independently to change delivery order. Select two copies, alter the outgoing amount/currency/order, or use a corrupt signature or stale timestamp to exercise rejection.

## Callback contract

The hosted F4 stock endpoint consumes successful payments only and validates its path-bound HMAC, five-minute clock window, payment key and order details. The hosted refund endpoint uses its own path-bound signature and refund key. Each HTTP delivery also includes the four `X-MockPay-*` headers and an HMAC-SHA256 over UTF-8 timestamp, nonce and the original body. Retries and replays reuse the event ID and body and generate a fresh nonce. The existing receivers use payment and refund keys for idempotency and do not consume the extra envelope headers.

Failure, cancellation and timeout are recorded in the gateway. Use hosted order cancellation or reservation expiry for stock release. There is no F4 failure/cancellation/timeout callback and no hosted checkout adapter that reads `MockPay__BaseUrl` in this revision. The integration test creates the payment from the checkout response and uses the actual hosted stock and refund handlers. Complete checkout UI integration belongs with the F12 checkout flow.

## Integration test

Build `ShopHost.Runtime`, `PlatformAdmin.API`, and `Shop.FunctionalTests` with the same artifacts path and `UseArtifactsOutput=true` so the fixture can locate the host assemblies. Set `ESHOP_TEST_MOCKPAY_DLL` to the built gateway DLL and `ESHOP_TEST_SHOP_CONNECTION` to an isolated PostgreSQL connection string, then run the test assembly directly:

```powershell
dotnet <artifacts-path>/bin/Shop.FunctionalTests/debug/Shop.FunctionalTests.dll --filter 'FullyQualifiedName~MockPayDeliversToHostedStockAndRefundEndpoints'
```
