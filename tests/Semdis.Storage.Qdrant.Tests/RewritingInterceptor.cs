using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Qdrant.Client;
using Qdrant.Client.Grpc;

namespace Semdis.Storage.Qdrant.Tests;

/// <summary>Stands between a client and its server, to make the server answer as a real one only rarely or never would.</summary>
/// <param name="reply">Given a request, the reply to answer with instead of sending it, or <see langword="null"/> to send it.</param>
/// <param name="change">Changes the reply to a request that was sent.</param>
internal sealed class RewritingInterceptor(Func<object, object?>? reply = null, Action<object, object>? change = null) : Interceptor
{
    public static QdrantClient Client(Uri address, RewritingInterceptor interceptor)
        => new InterceptedClient(GrpcChannel.ForAddress(address), interceptor);

    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request, ClientInterceptorContext<TRequest, TResponse> context, AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        if (reply?.Invoke(request) is TResponse instead)
        {
            return new AsyncUnaryCall<TResponse>(Task.FromResult(instead), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => [], () => { });
        }

        AsyncUnaryCall<TResponse> call = continuation(request, context);
        return new AsyncUnaryCall<TResponse>(Changed(request, call.ResponseAsync), call.ResponseHeadersAsync, call.GetStatus, call.GetTrailers, call.Dispose);
    }

    // A client built on a call invoker leaves the channel to its caller.
    private sealed class InterceptedClient(GrpcChannel channel, Interceptor interceptor)
        : QdrantClient(new QdrantGrpcClient(channel.CreateCallInvoker().Intercept(interceptor)))
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                channel.Dispose();
            }
        }
    }

    private async Task<TResponse> Changed<TResponse>(object request, Task<TResponse> response)
        where TResponse : class
    {
        TResponse answer = await response;
        change?.Invoke(request, answer);
        return answer;
    }
}
