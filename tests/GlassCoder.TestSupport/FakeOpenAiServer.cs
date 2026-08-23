using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace GlassCoder.TestSupport;

/// <summary>
/// A minimal OpenAI-compatible <c>/v1/chat/completions</c> endpoint, over a real socket.
/// <para>
/// This is what makes the integration tests worth running (workplan task 32). A faked
/// <c>IChatClient</c> proves the loop works; it proves nothing about the seam. Pointing the real
/// OpenAI client at a real socket exercises serialisation, the constrained-decoding properties
/// that get attached to the request, tool-call parsing and usage accounting - the parts that
/// break when a package version moves.
/// </para>
/// <para>
/// Written on <see cref="TcpListener"/> rather than <c>HttpListener</c> deliberately: HttpListener
/// needs URL ACL registration on Windows, which would make the test suite require elevation.
/// </para>
/// </summary>
public sealed class FakeOpenAiServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Queue<string> _responses = new();
    private readonly Lock _gate = new();
    private readonly Task _loop;

    /// <summary>Starts the server on a free loopback port.</summary>
    public FakeOpenAiServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptAsync);
    }

    /// <summary>Port the server is listening on.</summary>
    public int Port { get; }

    /// <summary>Base endpoint to configure a role with.</summary>
    public string Endpoint => $"http://127.0.0.1:{Port}/v1";

    /// <summary>
    /// Every <em>completion</em> body the server received, in order.
    /// <para>
    /// Model-list calls are deliberately absent. Every caller here indexes this to assert about a
    /// step - what the third request asked for - and a run now reads the model list on its way in
    /// to find out which checkpoint is behind its alias. Recording that here shifted every index
    /// by one and broke a dozen tests that were right about the thing they were testing. A GET
    /// with no body was never what this list was for.
    /// </para>
    /// </summary>
    public List<string> Requests { get; } = [];

    /// <summary>Every path the server was asked for, in order, model lists included.</summary>
    public List<string> Paths { get; } = [];

    /// <summary>Every <c>Authorization</c> header the server received, in order. Null when absent.</summary>
    public List<string?> AuthorizationHeaders { get; } = [];

    /// <summary>Aliases <c>GET /v1/models</c> reports as served.</summary>
    public List<string> ServedModels { get; } = ["worker"];

    /// <summary>
    /// What <c>GET /v1/models</c> reports as <c>data[].root</c> for every alias - the checkpoint
    /// the alias was served from. Null omits the field entirely, which is the shape of a server
    /// that does not volunteer it, and the case worth testing separately from a server that is
    /// simply down.
    /// </summary>
    public string? ServedCheckpoint { get; set; }

    /// <summary>What <c>GET /v1/models</c> reports as <c>data[].max_model_len</c>. Null omits it.</summary>
    public int? ServedContextTokens { get; set; }

    /// <summary>Status <c>GET /v1/models</c> answers with. Set it to 401 to fake a rejected key.</summary>
    public int ModelsStatusCode { get; set; } = 200;

    /// <summary>
    /// Status <c>POST /v1/chat/completions</c> answers with. Set it to fake a server that is up
    /// and refuses - the failure the harness has to describe, and one no faked
    /// <see cref="Microsoft.Extensions.AI.IChatClient"/> can produce, because the exception type
    /// and its response body come from the real SDK.
    /// </summary>
    public int ChatStatusCode { get; set; } = 200;

    /// <summary>
    /// Refuses one completion on its body: given the request JSON, return an error body to answer
    /// it with <c>400</c>, or null to let it through. For a server that accepts the plain
    /// completion and rejects the one carrying a property it does not know - vLLM's
    /// "Unexpected reasoning effort high" - which a global status code cannot fake.
    /// </summary>
    public Func<string, string?>? RefuseChat { get; set; }

    /// <summary>Body sent with a non-200 <see cref="ChatStatusCode"/>. Shaped like vLLM's.</summary>
    public string ChatErrorBody { get; set; } =
        """{"object":"error","message":"This model's maximum context length is 8192 tokens.","type":"BadRequestError","code":400}""";

    /// <summary>Queues a plain assistant message.</summary>
    public FakeOpenAiServer EnqueueText(string text)
    {
        Enqueue(JsonSerializer.Serialize(new
        {
            id = "chatcmpl-1",
            @object = "chat.completion",
            created = 1,
            model = "worker",
            choices = new[]
            {
                new { index = 0, message = new { role = "assistant", content = text }, finish_reason = "stop" },
            },
            usage = new { prompt_tokens = 11, completion_tokens = 7, total_tokens = 18 },
        }));

        return this;
    }

    /// <summary>
    /// Queues what a reasoning model's server sends back: the thinking in its own field beside
    /// the answer, and a finish reason of the caller's choosing.
    /// <para>
    /// vLLM 0.27 names the field <c>reasoning</c>; older vLLM, SGLang and llama.cpp name it
    /// <c>reasoning_content</c>. <paramref name="reasoningField"/> picks, so a test can prove the
    /// client reads both. An empty <paramref name="text"/> with <c>finish_reason: length</c> is
    /// the shape of a step that spent its whole output ceiling thinking - run b1b9763c.
    /// </para>
    /// </summary>
    public FakeOpenAiServer EnqueueReasoning(
        string reasoning,
        string? text,
        string finishReason = "stop",
        string reasoningField = "reasoning",
        int completionTokens = 4096)
    {
        Dictionary<string, object?> message = new(StringComparer.Ordinal)
        {
            ["role"] = "assistant",
            ["content"] = text,
            [reasoningField] = reasoning,
        };

        Enqueue(JsonSerializer.Serialize(new
        {
            id = "chatcmpl-3",
            @object = "chat.completion",
            created = 1,
            model = "worker",
            choices = new[]
            {
                new { index = 0, message, finish_reason = finishReason },
            },
            usage = new
            {
                prompt_tokens = 300,
                completion_tokens = completionTokens,
                total_tokens = 300 + completionTokens,
            },
        }));

        return this;
    }

    /// <summary>Queues an assistant message that calls a tool.</summary>
    public FakeOpenAiServer EnqueueToolCall(string name, string argumentsJson, string callId = "call_1")
    {
        Enqueue(JsonSerializer.Serialize(new
        {
            id = "chatcmpl-2",
            @object = "chat.completion",
            created = 1,
            model = "worker",
            choices = new[]
            {
                new
                {
                    index = 0,
                    message = new
                    {
                        role = "assistant",
                        content = (string?)null,
                        tool_calls = new[]
                        {
                            new
                            {
                                id = callId,
                                type = "function",
                                function = new { name, arguments = argumentsJson },
                            },
                        },
                    },
                    finish_reason = "tool_calls",
                },
            },
            usage = new { prompt_tokens = 23, completion_tokens = 9, total_tokens = 32 },
        }));

        return this;
    }

    /// <summary>The parsed body of a received request.</summary>
    public JsonElement Request(int index) => JsonDocument.Parse(Requests[index]).RootElement;

    /// <inheritdoc />
    public void Dispose()
    {
        _shutdown.Cancel();
        _listener.Stop();

        try
        {
            _loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Shutting down a listener races with the accept loop; nothing here is worth failing on.
        }

        _shutdown.Dispose();
    }

    private void Enqueue(string json)
    {
        lock (_gate)
        {
            _responses.Enqueue(json.ReplaceLineEndings(string.Empty));
        }
    }

    private string Next()
    {
        lock (_gate)
        {
            return _responses.Count > 0
                ? _responses.Dequeue()
                : """{"id":"x","object":"chat.completion","created":1,"model":"worker","choices":[{"index":0,"message":{"role":"assistant","content":"done"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""";
        }
    }

    private async Task AcceptAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_shutdown.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using NetworkStream stream = client.GetStream();
                ReceivedRequest received = await ReadRequestAsync(stream).ConfigureAwait(false);

                // Routed by path so a connection check can ask what is served before it asks for
                // a completion; everything else keeps answering chat completions as before.
                bool modelList = received.Path.EndsWith("/models", StringComparison.Ordinal);

                lock (_gate)
                {
                    Paths.Add(received.Path);

                    if (!modelList)
                    {
                        Requests.Add(received.Body);
                    }

                    AuthorizationHeaders.Add(received.Authorization);
                }
                int status = modelList ? ModelsStatusCode : ChatStatusCode;
                string? refusal = modelList || status != 200 ? null : RefuseChat?.Invoke(received.Body);
                if (refusal is not null)
                {
                    status = 400;
                }

                byte[] payload = Encoding.UTF8.GetBytes(
                    modelList ? ModelList(status)
                    : refusal is not null ? refusal
                    : status == 200 ? Next()
                    : ChatErrorBody);
                string headers =
                    string.Create(CultureInfo.InvariantCulture, $"HTTP/1.1 {status} {Reason(status)}\r\n") +
                    "Content-Type: application/json\r\n" +
                    string.Create(CultureInfo.InvariantCulture, $"Content-Length: {payload.Length}\r\n") +
                    "Connection: close\r\n\r\n";

                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers)).ConfigureAwait(false);
                await stream.WriteAsync(payload).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // A client that hung up mid-exchange is not a test failure.
            }
        }
    }

    private string ModelList(int status)
    {
        if (status != 200)
        {
            return JsonSerializer.Serialize(new { error = new { message = "invalid api key", code = status } });
        }

        List<object> data = [];
        lock (_gate)
        {
            foreach (string id in ServedModels)
            {
                // Built as a dictionary rather than an anonymous type so the optional fields can
                // be genuinely absent. Serialising them as null would be a different response.
                Dictionary<string, object> card = new(StringComparer.Ordinal)
                {
                    ["id"] = id,
                    ["object"] = "model",
                    ["created"] = 1,
                    ["owned_by"] = "glasscoder-tests",
                };

                if (ServedCheckpoint is { } checkpoint)
                {
                    card["root"] = checkpoint;
                }

                if (ServedContextTokens is { } context)
                {
                    card["max_model_len"] = context;
                }

                data.Add(card);
            }
        }

        return JsonSerializer.Serialize(new { @object = "list", data });
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        429 => "Too Many Requests",
        500 => "Internal Server Error",
        _ => "Error",
    };

    private static async Task<ReceivedRequest> ReadRequestAsync(NetworkStream stream)
    {
        byte[] buffer = new byte[16 * 1024];
        StringBuilder received = new();
        int contentLength = -1;
        int headerEnd = -1;
        string path = string.Empty;
        string? authorization = null;

        while (true)
        {
            int read = await stream.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            received.Append(Encoding.UTF8.GetString(buffer, 0, read));
            string text = received.ToString();

            if (headerEnd < 0)
            {
                headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (headerEnd >= 0)
                {
                    string[] lines = text[..headerEnd].Split("\r\n");
                    string[] requestLine = lines[0].Split(' ');
                    if (requestLine.Length >= 2)
                    {
                        path = requestLine[1];
                    }

                    foreach (string line in lines)
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            contentLength = int.Parse(line[15..].Trim(), CultureInfo.InvariantCulture);
                        }
                        else if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                        {
                            authorization = line[14..].Trim();
                        }
                    }

                    // A GET carries no body, so there is nothing further to wait for.
                    if (contentLength <= 0)
                    {
                        return new ReceivedRequest(path, authorization, string.Empty);
                    }
                }
            }

            if (headerEnd >= 0 && text.Length - (headerEnd + 4) >= contentLength)
            {
                return new ReceivedRequest(path, authorization, text.Substring(headerEnd + 4, contentLength));
            }
        }

        return new ReceivedRequest(path, authorization, string.Empty);
    }

    private sealed record ReceivedRequest(string Path, string? Authorization, string Body);
}
