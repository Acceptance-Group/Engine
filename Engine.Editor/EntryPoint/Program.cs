using Engine.Editor;
using Engine.Core;
using System.Runtime.CompilerServices;

namespace Engine.Editor;

class Program
{
    [ModuleInitializer]
    internal static void BootstrapImGuiNative()
    {
        ImGuiController.BootstrapNative();
    }

    [STAThread]
    static void Main(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg == "--devmode" || arg == "-devmode")
            {
                Engine.Core.System.DevMode = true;
                break;
            }
        }

        using var editor = new EditorApplication();
        editor.Run();
    }
}
