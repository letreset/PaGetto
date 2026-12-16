using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace PaGetto.Core.Tests.Support;

/// <summary>
/// An LDAP server without entries that accepts every bind, and closes its first connections when they
/// search.
/// </summary>
public sealed class FlakyLdapServer : IDisposable
{
    private const byte BindRequest = 0x60;
    private const byte SearchRequest = 0x63;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly int _connectionsToDrop;
    private int _connections;

    public FlakyLdapServer(int connectionsToDrop)
    {
        _connectionsToDrop = connectionsToDrop;
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int Connections => Volatile.Read(ref _connections);

    public void Dispose()
    {
        _listener.Stop();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                _ = ServeAsync(client, Interlocked.Increment(ref _connections) <= _connectionsToDrop);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Stopped.
        }
    }

    private static async Task ServeAsync(TcpClient client, bool drop)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                while (true)
                {
                    var (messageId, operation) = await ReadRequestAsync(stream);
                    if (operation is not (BindRequest or SearchRequest) || (operation == SearchRequest && drop))
                        return;

                    // A BindResponse (0x61) or SearchResultDone (0x65) with the result code success.
                    var response = operation == BindRequest ? (byte)0x61 : (byte)0x65;
                    byte[] body = [0x02, (byte)messageId.Length, .. messageId, response, 7, 0x0A, 1, 0, 0x04, 0, 0x04, 0];
                    await stream.WriteAsync((byte[])[0x30, (byte)body.Length, .. body]);
                }
            }
            catch (IOException)
            {
                // The client closed the connection.
            }
        }
    }

    /// <summary>
    /// Reads an LDAPMessage: a BER sequence of the message id and the operation.
    /// </summary>
    private static async Task<(byte[] MessageId, byte Operation)> ReadRequestAsync(NetworkStream stream)
    {
        var header = new byte[2];
        await stream.ReadExactlyAsync(header);

        int length = header[1];
        if (length >= 0x80)
        {
            var lengthBytes = new byte[length & 0x7F];
            await stream.ReadExactlyAsync(lengthBytes);
            length = 0;
            foreach (var b in lengthBytes)
                length = (length << 8) | b;
        }

        var body = new byte[length];
        await stream.ReadExactlyAsync(body);

        var idLength = body[1];
        return (body[2..(2 + idLength)], body[2 + idLength]);
    }
}
