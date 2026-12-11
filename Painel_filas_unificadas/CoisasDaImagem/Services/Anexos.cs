using CoisasDaImagem.Models;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace CoisasDaImagem.Services;

/// <summary>Pedido de exames eletrônico (tabela pex), com os exames pedidos (exs/exm).</summary>
public sealed record PedidoExame(DateTime Data, string Quem, bool Realizado, bool Cirurgia, IReadOnlyList<string> Exames)
{
    public string Titulo =>
        Cirurgia ? "Solicitação de internação/cirurgia"
        : Realizado ? "Exames realizados"
        : "Exames solicitados";

    public string Detalhe => Quem.Length > 0 ? $"{Data:dd/MM/yyyy HH:mm}, {Quem}" : $"{Data:dd/MM/yyyy HH:mm}";

    public string ExamesTexto => string.Join(Environment.NewLine, Exames);
}

/// <summary>
/// PDF ou imagem anexado a uma OS do paciente (img, ligada pela IMG_OSM).
/// É aqui que a recepção anexa o pedido médico, a autorização e o relatório.
/// </summary>
public sealed record Documento(
    decimal Codigo, int Pac, int OsmSerie, int OsmNum, string Nome, string Observacao,
    DateTime? Registrado, long Bytes, string Extensao, bool Destaque, string Caminho)
{
    /// <summary>Aviso da conferência (nome não bate, arquivo repetido), ou null.</summary>
    public string? Alerta { get; init; }

    public bool TemAlerta => Alerta is not null;
    public string AlertaTexto => Alerta ?? "";

    public string Titulo => Nome.Length > 0 ? Nome : $"Anexo {Codigo:0}";

    public string TamanhoTexto =>
        Bytes <= 0 ? "vazio"
        : Bytes < 1024 * 1024 ? $"{Math.Max(1, Bytes / 1024)} KB"
        : $"{Bytes / 1048576.0:0.0} MB";

    public string Detalhe =>
        $"{(Registrado is { } d ? d.ToString("dd/MM/yyyy HH:mm") : "sem data")}, OS {OsmSerie}/{OsmNum}, {TamanhoTexto}";

    public bool TemObservacao => Observacao.Length > 0;
}

public enum TipoArquivo { Desconhecido, Pdf, Imagem }

/// <summary>O que o arquivo é de verdade, pelo conteúdo, e um nome legível para avisos.</summary>
public sealed record Deteccao(TipoArquivo Tipo, string Descricao);

public sealed class ArquivoGrandeException : Exception
{
    public ArquivoGrandeException() : base("Arquivo grande demais para abrir no painel.") { }
}

public static class DetectorArquivo
{
    private static readonly HashSet<string> ExtensoesImagem =
        new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "png", "tif", "tiff", "gif", "bmp" };

    /// <summary>
    /// Olha os primeiros bytes. A extensão gravada no Smart não é confiável:
    /// às vezes mandam imagem com nome de PDF, documento do Word, arquivo vazio...
    /// </summary>
    public static Deteccao Detectar(ReadOnlySpan<byte> d)
    {
        if (d.Length == 0) return new(TipoArquivo.Desconhecido, "um arquivo vazio");

        var inicio = d[..Math.Min(d.Length, 1024)];
        if (inicio.IndexOf("%PDF-"u8) >= 0) return new(TipoArquivo.Pdf, "PDF");

        if (d.Length >= 4)
        {
            if (d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return new(TipoArquivo.Imagem, "imagem JPG");
            if (d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return new(TipoArquivo.Imagem, "imagem PNG");
            if ((d[0] == 0x49 && d[1] == 0x49 && d[2] == 0x2A && d[3] == 0x00) ||
                (d[0] == 0x4D && d[1] == 0x4D && d[2] == 0x00 && d[3] == 0x2A)) return new(TipoArquivo.Imagem, "imagem TIFF");
            if (d[0] == 0x47 && d[1] == 0x49 && d[2] == 0x46 && d[3] == 0x38) return new(TipoArquivo.Imagem, "imagem GIF");
            if (d[0] == 0x42 && d[1] == 0x4D) return new(TipoArquivo.Imagem, "imagem BMP");

            // Tipos que costumam aparecer quando o arquivo foi enviado errado
            if (d[0] == 0x50 && d[1] == 0x4B && d[2] == 0x03 && d[3] == 0x04)
                return new(TipoArquivo.Desconhecido, "um documento do Word/Excel ou um arquivo compactado");
            if (d[0] == 0xD0 && d[1] == 0xCF && d[2] == 0x11 && d[3] == 0xE0)
                return new(TipoArquivo.Desconhecido, "um documento antigo do Word/Excel");
        }

        var texto = System.Text.Encoding.ASCII.GetString(inicio).TrimStart().ToLowerInvariant();
        if (texto.StartsWith("<!doctype html") || texto.StartsWith("<html"))
            return new(TipoArquivo.Desconhecido, "uma página da web");
        if (d.Length < 200)
            return new(TipoArquivo.Desconhecido, "um arquivo quase vazio");

        return new(TipoArquivo.Desconhecido, "um tipo de arquivo desconhecido");
    }

    /// <summary>Aviso quando a extensão gravada não bate com o conteúdo, ou null se bate.</summary>
    public static string? AvisoExtensao(string extensao, Deteccao real)
    {
        var ext = extensao.Trim().TrimStart('.').ToLowerInvariant();
        if (ext.Length == 0) return null;

        if (ext == "pdf" && real.Tipo == TipoArquivo.Imagem)
            return $"Este arquivo foi enviado como PDF, mas é uma {real.Descricao}. Confira se é o documento certo.";
        if (ExtensoesImagem.Contains(ext) && real.Tipo == TipoArquivo.Pdf)
            return $"Este arquivo foi enviado como .{ext}, mas é um PDF. Confira se é o documento certo.";
        return null;
    }
}

/// <summary>
/// Uma página mostrada no popup. Guarda a imagem de origem (PNG da página do PDF, ou o próprio
/// arquivo de imagem) para poder redesenhar girada. Girar é só na tela: não muda o arquivo.
/// </summary>
public sealed class PaginaVm : Observavel
{
    private ImageSource _imagem;
    private readonly ImageSource _original;
    private int _graus;
    private bool _girando;

    public PaginaVm(int numero, ImageSource imagem, byte[] fonte, uint quadro)
    {
        Numero = numero;
        _imagem = _original = imagem;
        Fonte = fonte;
        Quadro = quadro;
    }

    public int Numero { get; }
    public string Rotulo => $"Página {Numero}";

    /// <summary>Bytes de onde a página sai (PNG da página do PDF, ou o arquivo de imagem).</summary>
    public byte[] Fonte { get; }

    /// <summary>Qual página dentro do arquivo (TIFF tem várias; PDF já vem separado por página).</summary>
    public uint Quadro { get; }

    public ImageSource Imagem { get => _imagem; private set => Definir(ref _imagem, value); }
    public bool Girando { get => _girando; private set => Definir(ref _girando, value); }
    public bool Livre => !Girando;

    /// <summary>Gira 90° para a direita (+90) ou para a esquerda (-90).</summary>
    public async Task GirarAsync(int delta)
    {
        if (Girando) return;
        Girando = true;
        Avisar(nameof(Livre));
        try
        {
            var novo = ((_graus + delta) % 360 + 360) % 360;
            // Voltou para a posição original: reaproveita a imagem do começo, sem redesenhar.
            Imagem = novo == 0 ? _original : await Renderizador.GirarAsync(Fonte, Quadro, novo);
            _graus = novo;
        }
        finally
        {
            Girando = false;
            Avisar(nameof(Livre));
        }
    }
}

public sealed record PaginasRenderizadas(IReadOnlyList<PaginaVm> Paginas, int Total);

/// <summary>
/// Transforma PDF ou imagem em páginas para mostrar na tela, tudo em memória:
/// o documento do paciente nunca é gravado em disco.
/// </summary>
public static class Renderizador
{
    public const int MaxPaginas = 40;
    private const uint LarguraPdf = 1600;
    private const uint LarguraMaxImagem = 2000;

    public static async Task<PaginasRenderizadas> RenderizarAsync(byte[] dados, TipoArquivo tipo)
    {
        using var stream = await ParaStreamAsync(dados);
        return tipo == TipoArquivo.Pdf ? await PdfAsync(stream) : await ImagemAsync(stream, dados);
    }

    private static async Task<InMemoryRandomAccessStream> ParaStreamAsync(byte[] dados)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var escritor = new DataWriter(stream))
        {
            escritor.WriteBytes(dados);
            await escritor.StoreAsync();
            escritor.DetachStream();
        }
        stream.Seek(0);
        return stream;
    }

    private static async Task<byte[]> LerBytesAsync(IRandomAccessStream stream)
    {
        var bytes = new byte[stream.Size];
        using var leitor = new DataReader(stream.GetInputStreamAt(0));
        await leitor.LoadAsync((uint)stream.Size);
        leitor.ReadBytes(bytes);
        return bytes;
    }

    private static async Task<PaginasRenderizadas> PdfAsync(IRandomAccessStream stream)
    {
        var documento = await PdfDocument.LoadFromStreamAsync(stream);
        var paginas = new List<PaginaVm>();

        for (uint i = 0; i < documento.PageCount && i < MaxPaginas; i++)
        {
            using var pagina = documento.GetPage(i);
            using var saida = new InMemoryRandomAccessStream();
            await pagina.RenderToStreamAsync(saida, new PdfPageRenderOptions { DestinationWidth = LarguraPdf });

            // Guarda a página desenhada (PNG) para poder girar depois sem abrir o PDF de novo.
            var png = await LerBytesAsync(saida);
            saida.Seek(0);

            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(saida);
            paginas.Add(new PaginaVm((int)i + 1, bitmap, png, 0));
        }

        return new PaginasRenderizadas(paginas, (int)documento.PageCount);
    }

    private static async Task<PaginasRenderizadas> ImagemAsync(IRandomAccessStream stream, byte[] dados)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);

        // Imagem de uma página só: o BitmapImage já respeita a rotação da foto do celular.
        if (decoder.FrameCount <= 1)
        {
            stream.Seek(0);
            var bitmap = new BitmapImage();
            if (decoder.PixelWidth > LarguraMaxImagem)
                bitmap.DecodePixelWidth = (int)LarguraMaxImagem;
            await bitmap.SetSourceAsync(stream);
            return new PaginasRenderizadas(new[] { new PaginaVm(1, bitmap, dados, 0) }, 1);
        }

        // TIFF com várias páginas (scanner): cada página vira uma imagem, reduzida para caber na memória.
        var paginas = new List<PaginaVm>();
        for (uint f = 0; f < decoder.FrameCount && f < MaxPaginas; f++)
        {
            var quadro = await decoder.GetFrameAsync(f);
            var imagem = await DesenharAsync(quadro, BitmapRotation.None);
            paginas.Add(new PaginaVm((int)f + 1, imagem, dados, f));
        }

        return new PaginasRenderizadas(paginas, (int)decoder.FrameCount);
    }

    /// <summary>
    /// Redesenha uma página girada (90, 180 ou 270 graus no sentido horário). Soma a rotação
    /// gravada pela câmera (EXIF) com a escolhida, para a foto de celular girar a partir de
    /// como já aparecia na tela.
    /// </summary>
    public static async Task<ImageSource> GirarAsync(byte[] fonte, uint quadro, int graus)
    {
        using var stream = await ParaStreamAsync(fonte);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var pagina = await decoder.GetFrameAsync(Math.Min(quadro, decoder.FrameCount - 1));

        var total = ((await RotacaoDaCameraAsync(pagina) + graus) % 360 + 360) % 360;
        return await DesenharAsync(pagina, total switch
        {
            90 => BitmapRotation.Clockwise90Degrees,
            180 => BitmapRotation.Clockwise180Degrees,
            270 => BitmapRotation.Clockwise270Degrees,
            _ => BitmapRotation.None,
        });
    }

    /// <summary>Reduz para no máximo 2000 px no lado maior (mantendo a proporção) e aplica a rotação.</summary>
    private static async Task<ImageSource> DesenharAsync(BitmapFrame quadro, BitmapRotation rotacao)
    {
        var maior = Math.Max(quadro.PixelWidth, quadro.PixelHeight);
        var escala = maior > LarguraMaxImagem ? (double)LarguraMaxImagem / maior : 1.0;
        var transformacao = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Round(quadro.PixelWidth * escala)),
            ScaledHeight = (uint)Math.Max(1, Math.Round(quadro.PixelHeight * escala)),
            InterpolationMode = BitmapInterpolationMode.Fant,
            Rotation = rotacao,
        };

        var pixels = await quadro.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transformacao,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);

        var fonte = new SoftwareBitmapSource();
        await fonte.SetBitmapAsync(pixels);
        return fonte;
    }

    /// <summary>Rotação gravada pela câmera do celular (EXIF), em graus no sentido horário.</summary>
    private static async Task<int> RotacaoDaCameraAsync(BitmapFrame quadro)
    {
        try
        {
            var lidas = await quadro.BitmapProperties.GetPropertiesAsync(new[] { "System.Photo.Orientation" });
            if (lidas.TryGetValue("System.Photo.Orientation", out var valor) && valor.Value is ushort orientacao)
                return orientacao switch { 6 => 90, 3 => 180, 8 => 270, _ => 0 };
        }
        catch (Exception)
        {
            // PNG, BMP e páginas de PDF não têm EXIF: fica sem rotação da câmera.
        }
        return 0;
    }
}
