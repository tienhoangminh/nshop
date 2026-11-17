using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Http;

namespace nShop.Inventory.Client;

public sealed class InventoryBearerTokenInterceptor(IHttpContextAccessor httpContextAccessor)
    : Interceptor
{
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        var existingHeaders = context.Options.Headers;
        if (existingHeaders?.Any(header => header.Key == "authorization") == true)
        {
            return continuation(request, context);
        }

        var authorization = httpContextAccessor.HttpContext?.Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(authorization))
        {
            return continuation(request, context);
        }

        var headers = new Metadata();
        if (existingHeaders is not null)
        {
            foreach (var header in existingHeaders)
            {
                headers.Add(header);
            }
        }

        headers.Add("authorization", authorization);
        var options = context.Options.WithHeaders(headers);
        return continuation(request, new ClientInterceptorContext<TRequest, TResponse>(
            context.Method,
            context.Host,
            options));
    }
}
