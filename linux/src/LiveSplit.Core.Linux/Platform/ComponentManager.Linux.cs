using LiveSplit.Model;
using LiveSplit.Options;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace LiveSplit.UI.Components;

public class ComponentManager
{
    public const string PATH_COMPONENTS = "Components/";
    public static string BasePath { get; set; }
    public static IDictionary<string, IComponentFactory> ComponentFactories { get; protected set; }
    public static IDictionary<string, IRaceProviderFactory> RaceProviderFactories { get; set; } = new Dictionary<string, IRaceProviderFactory>();

    static ComponentManager()
    {
        AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
    }

    private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
    {
        try
        {
            var reqName = new AssemblyName(args.Name);
            // Redirect legacy .NET Framework references (System.Drawing, System.Drawing.Common, System.Windows.Forms, System.Management, LiveSplit.View, etc.)
            if (reqName.Name is "System.Drawing"
                or "System.Drawing.Common"
                or "System.Windows.Forms"
                or "System.Management"
                or "LiveSplit.View"
                or "CustomFontDialog"
                or "WinFormsColor")
            {
                return typeof(LiveSplit.Linux.Compat.LinuxUiBridge).Assembly;
            }

            if (reqName.Name == "LiveSplit.Core")
            {
                return typeof(ComponentManager).Assembly;
            }

            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(loaded.GetName().Name, reqName.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return loaded;
                }
            }

            string compDir = GetComponentsDirectory();
            string candidate = Path.Combine(compDir, reqName.Name + ".dll");
            if (File.Exists(candidate))
            {
                return Assembly.LoadFrom(candidate);
            }
        }
        catch { }

        return null;
    }

    public static string GetComponentsDirectory()
    {
        string baseDir = !string.IsNullOrEmpty(BasePath) ? BasePath : AppContext.BaseDirectory;
        return Path.GetFullPath(Path.Combine(baseDir, "Components"));
    }

    public static void EnsureFactoriesLoaded()
    {
        ComponentFactories ??= LoadAllFactories<IComponentFactory>();
    }

    public static ILayoutComponent LoadLayoutComponent(string path, LiveSplitState state)
    {
        ComponentFactories ??= LoadAllFactories<IComponentFactory>();

        IComponent component;

        if (string.IsNullOrEmpty(path))
        {
            component = new SeparatorComponent();
        }
        else
        {
            // Handle Windows-style paths saved in .lsl files (e.g. "Components\\LiveSplit.Timer.dll" or "LiveSplit.Timer.dll")
            string fileName = Path.GetFileName(path.Replace('\\', '/'));
            if (!ComponentFactories.TryGetValue(fileName, out var factory))
            {
                // Case-insensitive lookup for cross-OS .lsl compatibility
                var match = ComponentFactories.FirstOrDefault(kv =>
                    string.Equals(kv.Key, fileName, StringComparison.OrdinalIgnoreCase));
                if (match.Value == null)
                {
                    return null;
                }
                factory = match.Value;
                fileName = match.Key;
            }

            component = factory.Create(state);
            path = fileName;
        }

        return new LayoutComponent(path, component);
    }

    public static IDictionary<string, T> LoadAllFactories<T>()
    {
        string path = GetComponentsDirectory();
        var dict = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(path))
        {
            Log.Warning($"Component directory \"{path}\" is missing! No components will be available.");
            return dict;
        }

        foreach (string dll in Directory.EnumerateFiles(path, "*.dll"))
        {
            T factory = LoadFactory<T>(dll);
            if (factory != null)
            {
                dict[Path.GetFileName(dll)] = factory;
            }
        }

        return dict;
    }

    public static T LoadFactory<T>(string path)
    {
        T factory = default;
        try
        {
            Assembly asm = Assembly.LoadFrom(path);
            var attr = (ComponentFactoryAttribute)Attribute
                .GetCustomAttribute(asm, typeof(ComponentFactoryAttribute));

            if (attr != null && typeof(T).IsAssignableFrom(attr.ComponentFactoryClassType))
            {
                factory = (T)attr.ComponentFactoryClassType
                    .GetConstructor([])
                    ?.Invoke(null);
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"Skipped loading component factory from '{Path.GetFileName(path)}': {ex.Message}");
        }

        return factory;
    }
}
