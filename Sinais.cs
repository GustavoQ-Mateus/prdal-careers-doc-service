using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using RabbitMQ.Client;

namespace DocService;

record Sinal(
    string Id,
    string OcorridoEm,
    string CorrelacaoId,
    string Origem,
    string Destino,
    string Tipo,
    string? Rota,
    int? Status,
    long? DuracaoMs);

sealed class EmissorSinais
{
    public const string Exchange = "prdal.demo.sinais";
    public const string HeaderOrigem = "x-prdal-origem";
    const string ValidadeMs = "10000";
    const int Capacidade = 1000;
    const string OrigemPadrao = "worker";
    static readonly HashSet<string> OrigensValidas = new(StringComparer.Ordinal) { "api", "worker", "ai-service", "batch" };
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    readonly Channel<Sinal> _fila = Channel.CreateBounded<Sinal>(
        new BoundedChannelOptions(Capacidade) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    readonly ILogger<EmissorSinais> _logger;
    readonly string? _url;
    IConnection? _conexao;
    IChannel? _canal;

    public EmissorSinais(IConfiguration config, ILogger<EmissorSinais> logger)
    {
        _logger = logger;
        Ligado = config["DEMO_GRAFO"]?.Trim() == "1";
        _url = config["RABBITMQ_URL"];
        if (Ligado) _ = Task.Run(RodarAsync);
    }

    public bool Ligado { get; }

    public static string OrigemDe(string? recebida) =>
        recebida is not null && OrigensValidas.Contains(recebida.Trim()) ? recebida.Trim() : OrigemPadrao;

    public static string? DestinoDaRota(PathString rota)
    {
        if (rota.StartsWithSegments("/render/pdf")) return "doc-service:pdf";
        if (rota.StartsWithSegments("/render/docx")) return "doc-service:docx";
        return null;
    }

    public void Emitir(string origem, string destino, string correlacaoId, string rota, int status, long duracaoMs)
    {
        if (!Ligado) return;
        _fila.Writer.TryWrite(new Sinal(
            Guid.NewGuid().ToString(),
            DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture),
            correlacaoId,
            origem,
            destino,
            "http",
            rota,
            status,
            duracaoMs));
    }

    async Task RodarAsync()
    {
        await foreach (var sinal in _fila.Reader.ReadAllAsync())
        {
            try
            {
                await PublicarAsync(sinal);
            }
            catch (Exception erro)
            {
                _logger.LogWarning("sinal descartado causa={Causa}", erro.GetType().Name);
                _canal = null;
                _conexao = null;
            }
        }
    }

    async Task PublicarAsync(Sinal sinal)
    {
        if (_canal is null || _canal.IsClosed)
        {
            _conexao = await new ConnectionFactory { Uri = new Uri(_url ?? string.Empty) }.CreateConnectionAsync();
            _canal = await _conexao.CreateChannelAsync();
        }
        var propriedades = new BasicProperties
        {
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Transient,
            Expiration = ValidadeMs,
            Headers = new Dictionary<string, object?>
            {
                ["mensagemId"] = sinal.Id,
                ["correlacaoId"] = sinal.CorrelacaoId,
                ["ocorridoEm"] = sinal.OcorridoEm,
            },
        };
        var corpo = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(sinal, Json));
        await _canal.BasicPublishAsync(Exchange, string.Empty, false, propriedades, corpo);
    }
}

static class Correlacao
{
    public const string Header = "x-correlacao-id";

    public static IApplicationBuilder UseCorrelacao(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            var recebido = context.Request.Headers[Header].ToString();
            var correlacao = string.IsNullOrWhiteSpace(recebido) ? Guid.NewGuid().ToString() : recebido.Trim();
            context.Response.Headers[Header] = correlacao;
            var logger = context.RequestServices.GetRequiredService<ILogger<EmissorSinais>>();
            var emissor = context.RequestServices.GetRequiredService<EmissorSinais>();
            var relogio = System.Diagnostics.Stopwatch.StartNew();
            using var escopo = logger.BeginScope(new Dictionary<string, object> { ["correlacaoId"] = correlacao });
            try
            {
                await next(context);
            }
            finally
            {
                var rota = context.Request.Path;
                logger.LogInformation(
                    "requisicao metodo={Metodo} rota={Rota} status={Status} duracaoMs={DuracaoMs}",
                    context.Request.Method, rota.Value, context.Response.StatusCode, relogio.ElapsedMilliseconds);
                var destino = EmissorSinais.DestinoDaRota(rota);
                if (destino is not null)
                {
                    emissor.Emitir(
                        EmissorSinais.OrigemDe(context.Request.Headers[EmissorSinais.HeaderOrigem]),
                        destino, correlacao, $"{context.Request.Method} {rota.Value}",
                        context.Response.StatusCode, relogio.ElapsedMilliseconds);
                }
            }
        });
    }
}
