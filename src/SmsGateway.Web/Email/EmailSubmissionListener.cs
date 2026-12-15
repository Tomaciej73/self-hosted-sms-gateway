using System.IO.Pipelines;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SmtpServer;
using SmtpServer.IO;
using SmtpServer.Net;

namespace SmsGateway.Web.Email;

// Use the entire PKCS#12 chain for STARTTLS, including intermediate certificates.
internal sealed class EmailSubmissionListener(SslStreamCertificateContext certificate, int connections) : IEndpointListenerFactory
{
    public IEndpointListener CreateListener(IEndpointDefinition endpointDefinition)
    {
        var listener = new TcpListener(endpointDefinition.Endpoint);
        listener.Start(connections);
        return new Listener(listener, certificate, connections);
    }

    private sealed class Listener(TcpListener listener, SslStreamCertificateContext certificate, int connections) : IEndpointListener
    {
        private readonly SemaphoreSlim slots = new(connections, connections);

        public async Task<ISecurableDuplexPipe> GetPipeAsync(ISessionContext context, CancellationToken ct)
        {
            await slots.WaitAsync(ct);
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
                context.Properties[EndpointListener.LocalEndPointKey] = client.Client.LocalEndPoint!;
                context.Properties[EndpointListener.RemoteEndPointKey] = client.Client.RemoteEndPoint!;
                return new SubmissionPipe(client, certificate, slots);
            }
            catch
            {
                client?.Dispose();
                slots.Release();
                throw;
            }
        }

        public void Dispose() => listener.Stop();
    }

    private sealed class SubmissionPipe(TcpClient client, SslStreamCertificateContext context, SemaphoreSlim slots) : ISecurableDuplexPipe
    {
        public PipeReader Input { get; private set; } = Reader(client.GetStream());
        public PipeWriter Output { get; private set; } = Writer(client.GetStream());
        private SslStream? ssl;
        private int disposed;
        public bool IsSecure => ssl?.IsAuthenticated == true;
        public SslProtocols SslProtocol => ssl?.SslProtocol ?? SslProtocols.None;

        public async Task UpgradeAsync(X509Certificate certificate, SslProtocols protocols, CancellationToken ct = default)
        {
            await Input.CompleteAsync();
            await Output.CompleteAsync();
            ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: true);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = context,
                EnabledSslProtocols = protocols
            }, ct);
            Input = Reader(ssl);
            Output = Writer(ssl);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            try
            {
                Output.Complete();
            }
            finally
            {
                ssl?.Dispose();
                client.Dispose();
                slots.Release();
            }
        }

        private static PipeReader Reader(Stream stream) => PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        private static PipeWriter Writer(Stream stream) => PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
    }
}
