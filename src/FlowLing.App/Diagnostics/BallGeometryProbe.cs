using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using FlowLing.App.Windows;

namespace FlowLing.App.Diagnostics;

public sealed record BallGeometryProbeOptions(string OutputDirectory)
{
    public const string SwitchName = "--ball-geometry-probe";

    public static bool TryParse(string[] args, out BallGeometryProbeOptions options)
    {
        options = new BallGeometryProbeOptions("");
        if (args.Length != 2 || !string.Equals(args[0], SwitchName, StringComparison.Ordinal))
            return false;

        if (string.IsNullOrWhiteSpace(args[1]))
            return false;

        options = new BallGeometryProbeOptions(args[1]);
        return true;
    }
}

public sealed record BallGeometryContract(
    GeometryRect HtmlViewBox,
    GeometryPoint HtmlSwirlOrigin,
    GeometryPoint ExpectedCanvasCenter,
    GeometryPoint XamlCenter)
{
    public static BallGeometryContract FromXaml(string xaml)
    {
        var viewBox = new GeometryRect(0, 0, 1024, 1024);
        var origin = viewBox.Center;
        var xamlCenter = ParseXamlSwirlCenter(xaml);

        return new BallGeometryContract(viewBox, origin, origin, xamlCenter);
    }

    private static GeometryPoint ParseXamlSwirlCenter(string xaml)
    {
        var document = XDocument.Parse(xaml);
        XNamespace xNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
        var transform = document
            .Descendants()
            .FirstOrDefault(element => (string?)element.Attribute(xNamespace + "Name") == "SwirlRotorRotation");

        if (transform == null)
            throw new InvalidOperationException("Could not find SwirlRotorRotation in BallWindow.xaml.");

        return new GeometryPoint(
            ParseDouble(RequiredAttribute(transform, "CenterX")),
            ParseDouble(RequiredAttribute(transform, "CenterY")));
    }

    private static string RequiredAttribute(XElement element, string name)
    {
        return (string?)element.Attribute(name)
            ?? throw new InvalidOperationException($"SwirlRotorRotation is missing {name}.");
    }

    private static double ParseDouble(string value)
    {
        return double.Parse(value, CultureInfo.InvariantCulture);
    }
}

public sealed record GeometryPoint(double X, double Y);
public sealed record GeometrySize(double Width, double Height);
public sealed record GeometryRect(double X, double Y, double Width, double Height)
{
    public GeometryPoint Center => new(X + Width / 2, Y + Height / 2);
}

public sealed record BallGeometryProbeResult(
    BallGeometryContract Contract,
    RuntimeGeometry Runtime,
    GeometryDeltas Deltas,
    string JsonPath,
    string PngPath);

public sealed record RuntimeGeometry(
    GeometryPoint XamlCenterInSwirlRotor,
    GeometryPoint XamlCenterInBallIconCanvas,
    GeometryPoint XamlCenterInBallRoot,
    GeometryPoint XamlCenterInBallIcon,
    GeometryPoint ExpectedCenterInBallRoot,
    GeometryPoint ExpectedCenterInBallIcon,
    GeometryPoint VisibleCenterInBallIconCanvas,
    GeometryPoint AlphaCentroidInBallIconCanvas,
    GeometryPoint AlphaCentroidInBallRoot,
    GeometryPoint XamlCenterInScreenshotPixels,
    GeometryRect VisibleBoundsInBallRoot,
    GeometryPoint VisibleCenterInBallRoot,
    double ScreenshotScale);

public sealed record GeometryDeltas(
    GeometryPoint XamlMinusExpectedCanvas,
    GeometryPoint RuntimeMinusExpectedBallRoot,
    GeometryPoint RuntimeMinusAlphaCentroidBallRoot,
    GeometryPoint RuntimeMinusVisibleCenterBallRoot);

public static class BallGeometryProbe
{
    private const double ScreenshotScale = 8;

    public static async Task<BallGeometryProbeResult> RunAsync(BallGeometryProbeOptions options)
    {
        var outputDirectory = Path.GetFullPath(options.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);

        var window = new BallWindow
        {
            Left = -10000,
            Top = -10000,
            Visibility = Visibility.Visible,
            ShowInTaskbar = false
        };

        window.Show();
        window.SetCachedText("geometry probe");
        await WaitForRenderedLayout(window);
        FreezeProbePose(window);
        await WaitForRenderedLayout(window);

        var repositoryRoot = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml"));
        var contract = BallGeometryContract.FromXaml(xaml);
        var runtime = MeasureRuntimeGeometry(window, contract);
        var deltas = new GeometryDeltas(
            Subtract(contract.XamlCenter, contract.ExpectedCanvasCenter),
            Subtract(runtime.XamlCenterInBallRoot, runtime.ExpectedCenterInBallRoot),
            Subtract(runtime.XamlCenterInBallRoot, runtime.AlphaCentroidInBallRoot),
            Subtract(runtime.XamlCenterInBallRoot, runtime.VisibleCenterInBallRoot));

        var jsonPath = Path.Combine(outputDirectory, "ball-geometry.json");
        var pngPath = Path.Combine(outputDirectory, "ball-geometry.png");
        var result = new BallGeometryProbeResult(contract, runtime, deltas, jsonPath, pngPath);

        SaveJson(jsonPath, result);
        SavePng(pngPath, window, runtime);
        window.Close();

        return result;
    }

    private static async Task WaitForRenderedLayout(Window window)
    {
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(320);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void FreezeProbePose(BallWindow window)
    {
        window.SwirlRotorRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        window.SwirlRotorRotation.Angle = 0;
    }

    private static RuntimeGeometry MeasureRuntimeGeometry(BallWindow window, BallGeometryContract contract)
    {
        var xamlCenter = ToWpfPoint(contract.XamlCenter);
        var expectedCanvasCenter = ToWpfPoint(contract.ExpectedCanvasCenter);

        var xamlCenterInCanvas = window.SwirlRotor.TransformToVisual(window.BallIconCanvas).Transform(xamlCenter);
        var xamlCenterInRoot = window.SwirlRotor.TransformToVisual(window.BallRoot).Transform(xamlCenter);
        var xamlCenterInIcon = window.SwirlRotor.TransformToVisual(window.BallIcon).Transform(xamlCenter);
        var expectedCenterInRoot = window.BallIconCanvas.TransformToVisual(window.BallRoot).Transform(expectedCanvasCenter);
        var expectedCenterInIcon = window.BallIconCanvas.TransformToVisual(window.BallIcon).Transform(expectedCanvasCenter);

        var visibleBounds = VisualTreeHelper.GetDescendantBounds(window.BallIconCanvas);
        var visibleBoundsInRoot = TransformRect(window.BallIconCanvas.TransformToVisual(window.BallRoot), visibleBounds);
        var visibleCenterInRoot = CenterOf(visibleBoundsInRoot);
        var rootToCanvas = window.BallIconCanvas.TransformToVisual(window.BallRoot).Inverse
            ?? throw new InvalidOperationException("Could not invert BallIconCanvas to BallRoot transform.");
        var alphaCentroidInCanvas = MeasureAlphaCentroid(window.BallIconCanvas);
        var alphaCentroidInRoot = window.BallIconCanvas.TransformToVisual(window.BallRoot).Transform(alphaCentroidInCanvas);

        return new RuntimeGeometry(
            ToGeometryPoint(xamlCenter),
            ToGeometryPoint(xamlCenterInCanvas),
            ToGeometryPoint(xamlCenterInRoot),
            ToGeometryPoint(xamlCenterInIcon),
            ToGeometryPoint(expectedCenterInRoot),
            ToGeometryPoint(expectedCenterInIcon),
            ToGeometryPoint(rootToCanvas.Transform(visibleCenterInRoot)),
            ToGeometryPoint(alphaCentroidInCanvas),
            ToGeometryPoint(alphaCentroidInRoot),
            new GeometryPoint(xamlCenterInRoot.X * ScreenshotScale, xamlCenterInRoot.Y * ScreenshotScale),
            ToGeometryRect(visibleBoundsInRoot),
            ToGeometryPoint(visibleCenterInRoot),
            ScreenshotScale);
    }

    private static Rect TransformRect(GeneralTransform transform, Rect rect)
    {
        var topLeft = transform.Transform(rect.TopLeft);
        var bottomRight = transform.Transform(rect.BottomRight);
        return new Rect(topLeft, bottomRight);
    }

    private static void SaveJson(string path, BallGeometryProbeResult result)
    {
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions
        {
            WriteIndented = true
        });
        File.WriteAllText(path, json);
    }

    private static void SavePng(string path, BallWindow window, RuntimeGeometry runtime)
    {
        var width = Math.Max(1, (int)Math.Ceiling(window.BallRoot.ActualWidth * ScreenshotScale));
        var height = Math.Max(1, (int)Math.Ceiling(window.BallRoot.ActualHeight * ScreenshotScale));

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(ScreenshotScale, ScreenshotScale));
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, window.BallRoot.ActualWidth, window.BallRoot.ActualHeight));
            context.DrawRectangle(new VisualBrush(window.BallRoot), null, new Rect(0, 0, window.BallRoot.ActualWidth, window.BallRoot.ActualHeight));

            DrawBounds(context, ToWpfRect(runtime.VisibleBoundsInBallRoot), Brushes.Gray);
            DrawCrosshair(context, ToWpfPoint(runtime.VisibleCenterInBallRoot), Brushes.Gray, 4);
            DrawCrosshair(context, ToWpfPoint(runtime.AlphaCentroidInBallRoot), Brushes.Green, 7);
            DrawCrosshair(context, ToWpfPoint(runtime.ExpectedCenterInBallRoot), Brushes.Blue, 9);
            DrawCrosshair(context, ToWpfPoint(runtime.XamlCenterInBallRoot), Brushes.Red, 5);
            context.Pop();
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void DrawBounds(DrawingContext context, Rect rect, Brush brush)
    {
        var pen = new Pen(brush, 0.5);
        context.DrawRectangle(null, pen, rect);
    }

    private static void DrawCrosshair(DrawingContext context, Point point, Brush brush, double radius)
    {
        var pen = new Pen(brush, 0.75);
        context.DrawLine(pen, new Point(point.X - radius, point.Y), new Point(point.X + radius, point.Y));
        context.DrawLine(pen, new Point(point.X, point.Y - radius), new Point(point.X, point.Y + radius));
        context.DrawEllipse(Brushes.White, pen, point, radius / 3, radius / 3);
    }

    private static Point MeasureAlphaCentroid(FrameworkElement element)
    {
        const int width = 1024;
        const int height = 1024;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);

        double totalAlpha = 0;
        double sumX = 0;
        double sumY = 0;
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            for (var x = 0; x < width; x++)
            {
                var alpha = pixels[row + x * 4 + 3];
                if (alpha == 0)
                    continue;

                totalAlpha += alpha;
                sumX += x * alpha;
                sumY += y * alpha;
            }
        }

        if (totalAlpha == 0)
            throw new InvalidOperationException("Could not measure alpha centroid because the rendered ball icon was empty.");

        return new Point(sumX / totalAlpha, sumY / totalAlpha);
    }

    private static string FindRepositoryRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, ".git")) &&
                    File.Exists(Path.Combine(directory.FullName, "src", "FlowLing.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException("Could not locate FlowLing repository root.");
    }

    private static GeometryPoint Subtract(GeometryPoint left, GeometryPoint right)
    {
        return new GeometryPoint(left.X - right.X, left.Y - right.Y);
    }

    private static Point ToWpfPoint(GeometryPoint point)
    {
        return new Point(point.X, point.Y);
    }

    private static Rect ToWpfRect(GeometryRect rect)
    {
        return new Rect(rect.X, rect.Y, rect.Width, rect.Height);
    }

    private static GeometryPoint ToGeometryPoint(Point point)
    {
        return new GeometryPoint(point.X, point.Y);
    }

    private static GeometryRect ToGeometryRect(Rect rect)
    {
        return new GeometryRect(rect.X, rect.Y, rect.Width, rect.Height);
    }

    private static Point CenterOf(Rect rect)
    {
        return new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
    }
}
