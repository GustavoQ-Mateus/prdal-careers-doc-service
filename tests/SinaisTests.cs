using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;

namespace DocService.Tests;

public class SinaisTests
{
    [Fact]
    public async Task CorrelacaoRecebidaVoltaNaResposta()
    {
        using var fabrica = ServicoAutenticadoTests.Fabrica("desenvolvimento", "");
        var cliente = fabrica.CreateClient();
        cliente.DefaultRequestHeaders.Add(Correlacao.Header, "corr-42");

        var resposta = await cliente.PostAsJsonAsync("/render/pdf", new { markdown = "# Nome" });

        Assert.Equal("corr-42", resposta.Headers.GetValues(Correlacao.Header).Single());
    }

    [Fact]
    public async Task SemCorrelacaoUmUuidEGerado()
    {
        using var fabrica = ServicoAutenticadoTests.Fabrica("desenvolvimento", "");

        var resposta = await fabrica.CreateClient().GetAsync("/health");

        Assert.True(Guid.TryParse(resposta.Headers.GetValues(Correlacao.Header).Single(), out _));
    }

    [Theory]
    [InlineData("/render/pdf", "doc-service:pdf")]
    [InlineData("/render/docx", "doc-service:docx")]
    [InlineData("/health", null)]
    public void RotaViraSubnoDoGrafo(string rota, string? esperado)
    {
        var destino = EmissorSinais.DestinoDaRota(new PathString(rota));

        Assert.Equal(esperado, destino);
    }

    [Theory]
    [InlineData("api", "api")]
    [InlineData("qualquer", "worker")]
    [InlineData(null, "worker")]
    public void OrigemDesconhecidaViraWorker(string? recebida, string esperada)
    {
        var origem = EmissorSinais.OrigemDe(recebida);

        Assert.Equal(esperada, origem);
    }
}
