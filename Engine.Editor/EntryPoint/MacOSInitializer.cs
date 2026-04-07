using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Engine.Editor;

/// <summary>
/// Handles platform-specific initialization for macOS with MoltenVK support.
/// On macOS, Vulkan is implemented through MoltenVK which translates Vulkan to Metal API.
/// </summary>
internal static class MacOSInitializer
{
    public static void Initialize()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        Console.WriteLine("[macOS] Initializing MoltenVK support...");

        string appDir = AppContext.BaseDirectory;
        string bundledMoltenVk = System.IO.Path.Combine(appDir, "libMoltenVK.dylib");
        string bundledVulkan = System.IO.Path.Combine(appDir, "libvulkan.dylib");

        // Try to load MoltenVK and set SDL hint BEFORE creating window
        string[] moltenvkPaths = new[]
        {
            bundledMoltenVk,
            bundledVulkan,
            "libMoltenVK.dylib",
            "libvulkan.dylib",
            "/usr/local/lib/libMoltenVK.dylib",
            "/opt/homebrew/Cellar/molten-vk/1.4.1/lib/libMoltenVK.dylib",
            "/opt/homebrew/lib/libMoltenVK.dylib"
        };

        string? foundMoltenVKPath = null;
        foreach (string path in moltenvkPaths)
        {
            try
            {
                if (NativeLibrary.TryLoad(path, out var handle))
                {
                    foundMoltenVKPath = path;
                    Console.WriteLine($"[macOS] MoltenVK loaded from: {path}");
                    break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[macOS] Failed to load {path}: {ex.Message}");
            }
        }

        if (foundMoltenVKPath == null)
        {
            Console.WriteLine("[macOS] WARNING: MoltenVK not found! Application may not work correctly.");
            Console.WriteLine("[macOS] Please install via: brew install molten-vk");
            // Don't throw - let the app continue, it will fail later with better error messages
            return;
        }
        
        // Set SDL hint for Vulkan library path.
        // Prefer bundled libvulkan shim from app bundle to avoid duplicate MoltenVK loads.
        string sdlVulkanPath = System.IO.File.Exists(bundledVulkan) ? bundledVulkan : foundMoltenVKPath;
        Environment.SetEnvironmentVariable("SDL_VULKAN_LIBRARY", sdlVulkanPath);
        
        // Set DYLD paths so Silk.NET can find libvulkan.dylib -> MoltenVK
        string mvkDir = System.IO.Path.GetDirectoryName(sdlVulkanPath) ?? "/opt/homebrew/Cellar/molten-vk/1.4.1/lib";
        Environment.SetEnvironmentVariable("DYLD_LIBRARY_PATH", $"{mvkDir}:{Environment.GetEnvironmentVariable("DYLD_LIBRARY_PATH")}");
        Environment.SetEnvironmentVariable("DYLD_FALLBACK_LIBRARY_PATH", $"{mvkDir}:/opt/homebrew/lib:/usr/local/lib");
        
        Console.WriteLine($"[macOS] Set DYLD paths to: {mvkDir}");
        
        // Force Silk.NET to use SDL backend
        Environment.SetEnvironmentVariable("SILK_WINDOWING", "sdl");
        Environment.SetEnvironmentVariable("SILK_INPUT", "sdl");  
        Environment.SetEnvironmentVariable("SILK_FORCE_SDL", "1");
        
        // Override Vulkan library loading to use MoltenVK on macOS
        try
        {
            NativeLibrary.SetDllImportResolver(
                typeof(Vk).Assembly,
                (libraryName, assembly, searchPath) =>
                {
                    // Only redirect Vulkan library loads. Do not hijack unrelated imports.
                    if (!libraryName.Contains("vulkan", StringComparison.OrdinalIgnoreCase))
                        return IntPtr.Zero;

                    Console.WriteLine($"[macOS] Vk DllImportResolver: {libraryName}");
                    // Redirect libvulkan to bundled MoltenVK first.
                    string[] mvkPaths = new[]
                    {
                        bundledVulkan,
                        bundledMoltenVk,
                        "libvulkan.dylib",
                        "libMoltenVK.dylib",
                        "/usr/local/lib/libMoltenVK.dylib",
                        "/opt/homebrew/lib/libMoltenVK.dylib"
                    };

                    foreach (string path in mvkPaths)
                    {
                        try
                        {
                            if (NativeLibrary.TryLoad(path, out var handle))
                            {
                                Console.WriteLine($"[macOS] MoltenVK loaded via DllImportResolver from: {path}");
                                return handle;
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[macOS] Failed to load {path}: {ex.Message}");
                        }
                    }

                    Console.WriteLine("[macOS] ERROR: MoltenVK not found via DllImportResolver!");
                    return IntPtr.Zero;
                });

            Console.WriteLine("[macOS] MoltenVK DllImportResolver registered");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[macOS] WARNING: Failed to register DllImportResolver: {ex.Message}");
            Console.WriteLine("[macOS] This may cause issues with Vulkan library loading");
        }
    }
}
