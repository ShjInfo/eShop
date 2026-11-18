#nullable enable
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using eShop.ClientApp.Exceptions;
using eShop.ClientApp.Services.Diagnostics;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services.RequestProvider;

public class RequestProvider(HttpMessageHandler _messageHandler, ClientErrorLogStore _errorLogStore, ISettingsService _settingsService) : IRequestProvider
{
    private Lazy<HttpClient> _httpClient =
        new(() =>
            {
                var httpClient = _messageHandler is not null ? new HttpClient(_messageHandler, disposeHandler: false) : new HttpClient();
                httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                return httpClient;
            },
            LazyThreadSafetyMode.ExecutionAndPublication);

    public async Task<TResult?> GetAsync<TResult>(string uri, string token = "")
    {
        try
        {
        var httpClient = GetOrCreateHttpClient(token);
        using var response = await httpClient.GetAsync(uri).ConfigureAwait(false);

        await HandleResponse(response).ConfigureAwait(false);

        var result = await ReadFromJsonAsync<TResult>(response.Content).ConfigureAwait(false);

        return result;
        }
        catch (ObjectDisposedException ex)
        {
            ResetHttpClient();
            await _errorLogStore.AddAsync(ex, $"HTTP GET reset {uri}");
            return default;
        }
        catch (HttpRequestException ex) { await _errorLogStore.AddAsync(ex, $"HTTP GET {uri}"); return default; }
        catch (TaskCanceledException ex) { await _errorLogStore.AddAsync(ex, $"HTTP GET {uri}"); return default; }
    }

    private void ResetHttpClient()
    {
        Interlocked.Exchange(ref _httpClient, new Lazy<HttpClient>(() =>
        {
            var httpClient = _messageHandler is not null ? new HttpClient(_messageHandler, disposeHandler: false) : new HttpClient();
            httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return httpClient;
        }, LazyThreadSafetyMode.ExecutionAndPublication));
    }

    public async Task<TResult?> PostAsync<TRequest, TResult>(string uri, TRequest data, string token = "", string header = "")
    {
        try
        {
        var httpClient = GetOrCreateHttpClient(token);

        if (!string.IsNullOrEmpty(header))
        {
            AddHeaderParameter(httpClient, header);
        }

        var requestContent = SerializeToJson(data);
        using HttpResponseMessage response = await httpClient.PostAsync(uri, requestContent).ConfigureAwait(false);

        await HandleResponse(response).ConfigureAwait(false);
        var result = await ReadFromJsonAsync<TResult>(response.Content).ConfigureAwait(false);

        return result;
        }
        catch (HttpRequestException ex) { await _errorLogStore.AddAsync(ex, $"HTTP POST {uri}"); throw; }
        catch (TaskCanceledException ex) { await _errorLogStore.AddAsync(ex, $"HTTP POST {uri}"); throw; }
    }

    public async Task<bool> PostAsync<TRequest>(string uri, TRequest data, string token = "", string header = "")
    {
        var httpClient = GetOrCreateHttpClient(token);

        if (!string.IsNullOrEmpty(header))
        {
            AddHeaderParameter(httpClient, header);
        }

        var requestContent = SerializeToJson(data);
        using var response = await httpClient.PostAsync(uri, requestContent).ConfigureAwait(false);

        await HandleResponse(response).ConfigureAwait(false);

        return response.IsSuccessStatusCode;
    }

    public async Task<TResult?> PostAsync<TResult>(string uri, string data, string clientId, string clientSecret)
       
    {
        var httpClient = GetOrCreateHttpClient(string.Empty);

        if (!string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(clientSecret))
        {
            AddBasicAuthenticationHeader(httpClient, clientId, clientSecret);
        }

        using var content = new StringContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
        using var response = await httpClient.PostAsync(uri, content).ConfigureAwait(false);

        await HandleResponse(response).ConfigureAwait(false);
        var result = await ReadFromJsonAsync<TResult>(response.Content).ConfigureAwait(false);

        return result;
    }

    public async Task<TResult?> PutAsync<TResult>(string uri, TResult data, string token = "", string header = "")
    {
        var httpClient = GetOrCreateHttpClient(token);

        if (!string.IsNullOrEmpty(header))
        {
            AddHeaderParameter(httpClient, header);
        }

        var requestContent = SerializeToJson(data);
        using HttpResponseMessage response = await httpClient.PutAsync(uri, requestContent).ConfigureAwait(false);

        await HandleResponse(response).ConfigureAwait(false);
        var result = await ReadFromJsonAsync<TResult>(response.Content).ConfigureAwait(false);

        return result;
    }

    public async Task<TResult?> PutStreamAsync<TResult>(
        string uri,
        Stream content,
        string contentType,
        IDictionary<string, string>? headers = null,
        string token = "")
    {
        ArgumentNullException.ThrowIfNull(content);

        var httpClient = GetOrCreateHttpClient(token);
        using var request = new HttpRequestMessage(HttpMethod.Put, uri);
        using var requestContent = new StreamContent(content);
        requestContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        request.Content = requestContent;

        if (headers is not null)
        {
            foreach (var (name, value) in headers)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        using var response = await httpClient.SendAsync(request).ConfigureAwait(false);
        await HandleResponse(response).ConfigureAwait(false);
        return await ReadFromJsonAsync<TResult>(response.Content).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string uri, string token = "")
    {
        var httpClient = GetOrCreateHttpClient(token);
        using var response = await httpClient.DeleteAsync(uri).ConfigureAwait(false);
        await HandleResponse(response).ConfigureAwait(false);
    }

    private HttpClient GetOrCreateHttpClient(string token = "")
    {
        var httpClient = _httpClient.Value;

        httpClient.DefaultRequestHeaders.Authorization =
            !string.IsNullOrEmpty(token)
                ? new AuthenticationHeaderValue("Bearer", token)
                : null;
        httpClient.DefaultRequestHeaders.Remove("X-Machine-Id");
        if (!string.IsNullOrWhiteSpace(_settingsService.MachineId))
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation("X-Machine-Id", _settingsService.MachineId);

        return httpClient;
    }

    private static void AddHeaderParameter(HttpClient httpClient, string parameter)
    {
        if (httpClient == null)
        {
            return;
        }

        if (string.IsNullOrEmpty(parameter))
        {
            return;
        }

        httpClient.DefaultRequestHeaders.Add(parameter, Guid.NewGuid().ToString());
    }

    private static void AddBasicAuthenticationHeader(HttpClient httpClient, string clientId, string clientSecret)
    {
        if (httpClient == null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            return;
        }

        httpClient.DefaultRequestHeaders.Authorization = new BasicAuthenticationHeaderValue(clientId, clientSecret);
    }

    private static async Task HandleResponse(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new ServiceAuthenticationException(content);
            }

            throw new HttpRequestExceptionEx(response.StatusCode, content);
        }
    }

    private static async Task<T?> ReadFromJsonAsync<T>(HttpContent content)
    {
        using var contentStream = await content.ReadAsStreamAsync().ConfigureAwait(false);
        var data = await JsonSerializer.DeserializeAsync(contentStream, typeof(T), EShopJsonSerializerContext.Default).ConfigureAwait(false);
        return (T?)data;
    }

    private static JsonContent SerializeToJson<T>(T data)
    {
        var typeInfo = EShopJsonSerializerContext.Default.GetTypeInfo(typeof(T)) ?? throw new InvalidOperationException($"Missing type info for {typeof(T)}");
        return JsonContent.Create(data, typeInfo);
    }
}

