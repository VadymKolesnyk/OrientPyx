using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;

namespace OrientPyx.DataAccess.Online;

/// <summary>
/// <see cref="IMopUploader"/> over HTTP, as MeOS posts «Resultat online» (<c>onlineresults.cpp</c>, <c>Download::postFile</c>):
/// a POST of the document with the headers <c>competition</c> (the id, letters and digits only) and <c>pwd</c> (when
/// set), as <c>text/plain</c> — or, with compression on and a body over 1 KB (or <see cref="MopUploadRequest.ForceZip"/>),
/// as <c>application/zip</c> holding one entry. The body is the bytes MeOS posts: it writes the document to a text-mode
/// file on Windows and posts that file, so every line ends in CR LF (<see cref="OnTheWire"/>). A <c>User-Agent</c> names
/// the program (MeOS sends «MeOS»; a request without one is what web firewalls block first). The answer is read whatever
/// the HTTP status: a <c>&lt;MOPStatus status="…"/&gt;</c> is the server's word; anything else is
/// <see cref="MopServerStatus.NotMop"/>, or a classified failure when the HTTP status says so. The client is
/// <see cref="HttpOutput"/>'s (a field-day network); tests pass their own.
/// </summary>
public sealed class MopUploader : IMopUploader, IDisposable
{
    private const string ZipEntryName = "mop.xml";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public MopUploader() : this(HttpOutput.CreateClient(), ownsHttp: true)
    {
    }

    public MopUploader(HttpClient http, bool ownsHttp = false)
    {
        _http = http;
        _ownsHttp = ownsHttp;
    }

    public async Task<MopUploadAnswer> PostAsync(MopUploadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Uri.TryCreate(request.Url.Trim(), UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            throw new PublishException(PublishFailureKind.BadRequest, $"not an http(s) address: «{request.Url}»");

        var bytes = new UTF8Encoding(false).GetBytes(OnTheWire(request.Body));
        var zipped = request.Compress && (request.ForceZip || bytes.Length > MopUploadRequest.CompressAbove);
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(zipped ? Zip(bytes) : bytes)
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue(zipped ? "application/zip" : "text/plain");
        message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        message.Headers.TryAddWithoutValidation("competition", MopUploadRequest.CompetitionHeader(request.CompetitionId));
        if (!string.IsNullOrEmpty(request.Password))
            message.Headers.TryAddWithoutValidation("pwd", request.Password);

        using var response = await HttpOutput.SendAsync(_http, message, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (StatusOf(text) is { } status)
            return new MopUploadAnswer(status, zipped, HttpOutput.Trim(text));
        if (!response.IsSuccessStatusCode)
            throw HttpOutput.StatusFailure((int)response.StatusCode, "MOP", text);
        return new MopUploadAnswer(MopServerStatus.NotMop, zipped, HttpOutput.Trim(text));
    }

    /// <summary>The program's name and version, with the protocol it speaks.</summary>
    public static string UserAgent { get; } =
        $"OrientPyx/{(Assembly.GetEntryAssembly() ?? typeof(MopUploader).Assembly).GetName().Version?.ToString(3) ?? "0"} (MeOS MOP 2.0)";

    /// <summary>A document as MeOS puts it on the wire: every line ended by CR LF (a value never holds a raw line break —
    /// <c>MopXml</c> writes it as <c>&amp;#10;</c>).</summary>
    public static string OnTheWire(string body) => body.Replace("\r\n", "\n").Replace("\n", "\r\n");

    /// <summary>The status of a MOP answer (<c>&lt;MOPStatus status="OK"/&gt;</c>); null when the text is not one.</summary>
    public static MopServerStatus? StatusOf(string text)
    {
        XDocument doc;
        try
        {
            // A server's answer is not trusted: no DTD.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(text.Trim().TrimStart((char)0xFEFF)), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
        var element = doc.Root is { } root && root.Name.LocalName == "MOPStatus"
            ? root
            : doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "MOPStatus");
        if (element is null)
            return null;
        var value = ((string?)element.Attribute("status")
                     ?? element.Elements().FirstOrDefault(e => e.Name.LocalName == "status")?.Value
                     ?? string.Empty).Trim().ToUpperInvariant();
        return value switch
        {
            "OK" => MopServerStatus.Ok,
            "BADCMP" => MopServerStatus.BadCompetition,
            "BADPWD" => MopServerStatus.BadPassword,
            "NOZIP" => MopServerStatus.NoZip,
            "ERROR" => MopServerStatus.Error,
            _ => MopServerStatus.Unknown
        };
    }

    // A zip with the document as its one entry.
    private static byte[] Zip(byte[] body)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = archive.CreateEntry(ZipEntryName, CompressionLevel.Optimal).Open();
            entry.Write(body);
        }
        return stream.ToArray();
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
