using System.Windows;

namespace ACViewer.AC2.Wpf;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application();
        app.Run(new Ac2Window(args));
    }
}
