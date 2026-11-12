using System.Globalization;
namespace VTR.UI;
public sealed record RenderRequest(string Output, int Width, int Height, float Scale, string Screen, string Source = "demo")
{
    public static RenderRequest Parse(string[] args)
    {
        const string usage = "Usage: --render <png> <WxH> <scale> <demo|api> --screen <login|lobby|broadcast|vr|admin|roles|roles-delete|settings|account|confirm|upload|error|disconnect|lobby2|lobby2b|edit2|roles2>";
        if (args.Length != 7 || args[0] != "--render" || args[4] is not ("demo" or "api") || args[5] != "--screen") throw new ArgumentException(usage);
        var wh = args[2].ToLowerInvariant().Split('x');
        if (wh.Length != 2 || !int.TryParse(wh[0], out int width) || !int.TryParse(wh[1], out int height) ||
            !float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float scale) ||
            !float.IsFinite(scale) || scale < .5f || scale > 4 || width > 8192 || height > 8192 || width / scale < 960 || height / scale < 700)
            throw new ArgumentException("Canvas must provide at least 960×700 logical units; scale .5–4.");
        if (!ShellState.Screens.Contains(args[6])) throw new ArgumentException(usage);
        return new(args[1], width, height, scale, args[6], args[4]);
    }
}
