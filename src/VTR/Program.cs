using System.Globalization;
using VTR.UI;
namespace VTR;
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length > 0)
        {
            try
            {
                var request = RenderRequest.Parse(args);
                var state = PrototypeState.Fixture(request.Screen);
                using var bitmap = new Bitmap(request.Width, request.Height);
                using (var graphics = Graphics.FromImage(bitmap))
                using (var canvas = new GdiCanvas(graphics))
                using (var scene = new Scene(canvas, bitmap.Size, request.Scale, state)) PrototypeScene.Draw(scene, state);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.Output))!);
                bitmap.Save(request.Output, System.Drawing.Imaging.ImageFormat.Png);
                Console.WriteLine($"RENDER_OK {request.Output} {request.Width}x{request.Height} scale={request.Scale.ToString(CultureInfo.InvariantCulture)} screen={request.Screen}");
            }
            catch (Exception ex) { Console.Error.WriteLine("RENDER_FAIL " + ex.Message); Environment.ExitCode = 1; }
            return;
        }
        Application.Run(new MainForm());
    }
}
