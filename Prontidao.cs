namespace DocService;

sealed class Prontidao
{
    const string MarkdownDeAquecimento = "# Prontidao";
    readonly Task aquecimento;

    public Prontidao()
    {
        aquecimento = Task.Run(() => PdfRenderer.Render(MarkdownParser.Parse(MarkdownDeAquecimento)));
    }

    public IResult Responder() => aquecimento.IsCompletedSuccessfully
        ? Results.Json(new ProntidaoResponse("doc-service", "pronto"))
        : Results.Json(new ProntidaoResponse("doc-service", "indisponivel"), statusCode: StatusCodes.Status503ServiceUnavailable);

    public Task Aguardar() => aquecimento;
}

record ProntidaoResponse(string Service, string Status);
