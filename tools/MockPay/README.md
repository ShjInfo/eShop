# MockPay

Standalone development gateway. The project is outside the application solution and is marked non-publishable. Startup rejects Production, non-loopback URLs and missing shop secrets. The gateway keeps payments, refund requests and delivery attempts in memory. Restarting it clears the data.

## Local run

Generate one test secret and give it to the isolated hosted shop as `StockPayments__ShopSecret` and `RefundCallbacks__ShopSecret`. Set the same secret in this process. Use the actual hosted shop HTTP origin and keep the values in the development shell.

Set `Payments__Gateway__BaseUrl` on the isolated hosted platform to the gateway origin and set
`RefundCallbacks__RequireEventEnvelope=true` for the isolated refund receiver. The platform creates the session
after checkout commits, returns its `payUrl`, and MAUI opens it. A pending order can resume the same
session from the order list. If session creation fails, the existing order stays available to resume.
The platform validates the configured origin at startup and refuses a loopback gateway in Production.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:MockPay__BaseUrl = 'http://127.0.0.1:5680'
$env:MockPay__CallbackOrigin = 'http://127.0.0.1:5670'
$env:MockPay__Secret = $testShopSecret
dotnet run --project tools/MockPay --no-launch-profile
```

For more than one shop, set `MockPay__Shops__<shopId>` for each shop. The hosted receiver must be configured with the corresponding test secret. `MockPay__RetryCount` defaults to three, using delays of 1, 5 and 30 seconds after failed attempts.

- For standalone API testing, POST JSON to `/api/payments` with `shopId`, `shopKey`, `orderKey`, `amount`, `currencyCode` (CNY), and optionally `expiresAt` (UTC). Open the returned `payUrl`. The same shop/order and identical request return the existing payment. Altered details return 409.
- Use the cashier to confirm success, failure, cancellation or timeout. The success control also supports a late payment after expiry. Inspect the platform response in `GET /api/payments/{paymentId}`.
- POST to `/api/payments/{paymentId}/refunds` with `refundId`, `amount`, and optional `returnKey` for a posted return. Cumulative refunds are capped at the payment amount. On the existing refund receiver a full unshipped refund reverses deducted stock; a shipped refund must reference the posted return.
- Visit `/admin` to view attempts or replay a callback. Delay events independently to change delivery order. Select two copies, alter the outgoing amount/currency/order, or use a corrupt signature or stale timestamp to exercise rejection.

## Callback contract

The F4 stock endpoint accepts `succeeded`, `failed`, `canceled`, and `expired` outcomes. Only pending
unpaid orders can release reservations through a negative outcome. A subsequent success on a closed order
records `RefundRequired`. The refund endpoint continues to use the existing refund contract.

Each HTTP delivery carries the existing path-bound signature and the provider-neutral `X-Payment-*`
headers (Signature, Timestamp, Nonce and Event-Id). The envelope uses HMAC-SHA256 over UTF-8 timestamp,
nonce and the original body and checks a five-minute window. The signed body contains `eventId`, which
must match the header. MockPay also sends the original `X-MockPay-*` aliases. The platform stores nonce
claims and event results in the same PostgreSQL transaction as the business update. Retries use fresh
nonces and receive the stored result for an identical event. Reusing a nonce or changing the body under
an existing event ID returns 409. A gateway configured through `Payments__Gateway__BaseUrl` requires the
envelope for stock callbacks. Other installations can require it with `Payments__RequireEventEnvelope`.
The separate refund setting allows existing refund senders to migrate independently.

## Integration test

Build `ShopHost.Runtime`, `PlatformAdmin.API`, and `Shop.FunctionalTests` with the same artifacts path and `UseArtifactsOutput=true` so the fixture can locate the host assemblies. Set `ESHOP_TEST_MOCKPAY_DLL` to the built gateway DLL and `ESHOP_TEST_SHOP_CONNECTION` to an isolated PostgreSQL connection string, then run the test assembly directly:

```powershell
dotnet <artifacts-path>/bin/Shop.FunctionalTests/debug/Shop.FunctionalTests.dll --filter 'FullyQualifiedName~MockPayDeliversToHostedStockAndRefundEndpoints'
```
## Signed refund commands

Set `MockPay:RequireSignedRefunds=true` for the isolated rental walkthrough. The refund endpoint checks the shop header, timestamp and HMAC for the request path and exact JSON body, scoped to `mockpay-refund-command-v1`. The shop on the signed request must own the original payment. Existing development scenarios may use their current gateway configuration.
