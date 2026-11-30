using LiveSplit.Options;
using LiveSplit.UI.Components;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Windows.Forms;

namespace LiveSplit.Model;

public enum AutoSplitterType
{
    Component,
    Script,
    AutoSplittingRuntimeScript
}

public class AutoSplittingRuntimeInfo
{
    public string URL { get; set; }
    public string Description { get; set; }
    public string Website { get; set; }
}

public class AutoSplitter : ICloneable
{
    public const string NativeSourceSplitComponentDll = "LiveSplit.SourceSplit.Linux.dll";
    public const string NativeBunnySplitComponentDll = "LiveSplit.BunnySplit.Linux.dll";

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LiveSplit-Linux/1.0");
        return client;
    }

    public string Description { get; set; }
    public IEnumerable<string> Games { get; set; }
    public bool IsActivated => Component != null;
    public List<string> URLs { get; set; } = [];
    public string LocalPath => Path.GetFullPath(Path.Combine(ComponentManager.GetComponentsDirectory(), FileName));
    public string FileName => URLs is { Count: > 0 } ? URLs[0][(URLs[0].LastIndexOf('/') + 1)..] : string.Empty;
    public AutoSplitterType Type { get; set; }
    public bool ShowInLayoutEditor { get; set; }
    public IComponent Component { get; set; }
    public IComponentFactory Factory { get; set; }
    public bool IsDownloaded => !string.IsNullOrEmpty(FileName) && File.Exists(LocalPath);
    public string Website { get; set; }
    public AutoSplittingRuntimeInfo AutoSplittingRuntime { get; set; }
    public bool IsUsingAutoSplittingRuntime { get; private set; }
    public string ActiveRuntimeLabel { get; private set; }

    public string NativeLinuxOverrideDll
    {
        get
        {
            if (Type != AutoSplitterType.Component || ComponentManager.ComponentFactories == null)
                return null;

            if (string.Equals(FileName, "LiveSplit.SourceSplit.dll", StringComparison.OrdinalIgnoreCase)
                && ComponentManager.ComponentFactories.ContainsKey(NativeSourceSplitComponentDll))
            {
                return NativeSourceSplitComponentDll;
            }

            if (string.Equals(FileName, "LiveSplit.BunnySplit.dll", StringComparison.OrdinalIgnoreCase)
                && ComponentManager.ComponentFactories.ContainsKey(NativeBunnySplitComponentDll))
            {
                return NativeBunnySplitComponentDll;
            }

            return null;
        }
    }

    public bool HasNativeLinuxOverride => NativeLinuxOverrideDll != null;

    /// <summary>
    /// True if this registry entry can run natively on Linux (native override, ASL script, ASR WASM, or has ASR WASM alternative).
    /// </summary>
    public bool IsLinuxAutoActivatable =>
        HasNativeLinuxOverride
        || Type == AutoSplitterType.Script
        || Type == AutoSplitterType.AutoSplittingRuntimeScript
        || !string.IsNullOrWhiteSpace(AutoSplittingRuntime?.URL);

    public void Activate(LiveSplitState state)
    {
        if (IsActivated) return;

        try
        {
            ComponentManager.EnsureFactoriesLoaded();
            IsUsingAutoSplittingRuntime = false;

            // 1. Native Linux & Proton override (SourceSplit Linux for HL2/Portal/Source, BunnySplit Linux for HL1/GoldSrc)
            string overrideDll = NativeLinuxOverrideDll;
            if (overrideDll != null)
            {
                Factory = ComponentManager.ComponentFactories[overrideDll];
                Component = Factory.Create(state);
                ActiveRuntimeLabel = overrideDll == NativeBunnySplitComponentDll
                    ? "Native Linux & Proton (GoldSrc / BunnySplit Linux)"
                    : "Native Linux & Proton (SourceSplit Linux)";
                Log.Info($"Activated native Linux/Proton override '{overrideDll}' for '{FileName}'");
                return;
            }

            // 2. For Windows-only Component DLLs that ALSO provide a cross-platform ASR .wasm in the registry (e.g. Hollow Knight),
            //    automatically use the cross-platform WebAssembly Auto Splitting Runtime on Linux!
            if (Type == AutoSplitterType.Component && !string.IsNullOrWhiteSpace(AutoSplittingRuntime?.URL))
            {
                ActivateAutoSplittingRuntime(state);
                return;
            }

            if (!IsDownloaded || Type == AutoSplitterType.Script || Type == AutoSplitterType.AutoSplittingRuntimeScript)
            {
                DownloadFiles();
            }

            switch (Type)
            {
                case AutoSplitterType.Component:
                    if (!ComponentManager.ComponentFactories.TryGetValue(FileName, out var compFactory) || compFactory == null)
                    {
                        compFactory = ComponentManager.LoadFactory<IComponentFactory>(LocalPath);
                        if (compFactory != null)
                        {
                            ComponentManager.ComponentFactories[FileName] = compFactory;
                        }
                    }

                    if (compFactory == null)
                    {
                        throw new InvalidOperationException(
                            $"Component '{FileName}' could not be loaded on Linux (it may require Windows-only APIs).");
                    }

                    Factory = compFactory;
                    Component = Factory.Create(state);
                    ActiveRuntimeLabel = $"Component ({FileName})";
                    break;

                case AutoSplitterType.Script:
                    Factory = ComponentManager.ComponentFactories["LiveSplit.ScriptableAutoSplit.dll"];
                    Component = ((dynamic)Factory).Create(state, LocalPath);
                    ActiveRuntimeLabel = $"ASL Script ({FileName})";
                    break;

                case AutoSplitterType.AutoSplittingRuntimeScript:
                    Factory = ComponentManager.ComponentFactories["LiveSplit.AutoSplittingRuntime.dll"];
                    Component = ((dynamic)Factory).Create(state, LocalPath);
                    IsUsingAutoSplittingRuntime = true;
                    ActiveRuntimeLabel = $"ASR WASM ({FileName})";
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show(state?.Form, "The Auto Splitter could not be activated. (" + ex.Message + ")", "Activation Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>
    /// Downloads and activates the cross-platform WebAssembly (Auto Splitting Runtime) variant if listed in LiveSplit.AutoSplitters.xml.
    /// </summary>
    public void ActivateAutoSplittingRuntime(LiveSplitState state)
    {
        if (IsActivated || string.IsNullOrWhiteSpace(AutoSplittingRuntime?.URL))
            return;

        try
        {
            ComponentManager.EnsureFactoriesLoaded();
            string url = AutoSplittingRuntime.URL.Trim();
            string fileName = url[(url.LastIndexOf('/') + 1)..];
            string compDir = ComponentManager.GetComponentsDirectory();
            Directory.CreateDirectory(compDir);
            string localPath = Path.GetFullPath(Path.Combine(compDir, fileName));
            DownloadSingleFile(url, localPath);

            Factory = ComponentManager.ComponentFactories["LiveSplit.AutoSplittingRuntime.dll"];
            Component = ((dynamic)Factory).Create(state, localPath);
            IsUsingAutoSplittingRuntime = true;
            ActiveRuntimeLabel = $"ASR WASM ({fileName})";
            Log.Info($"Activated Auto Splitting Runtime WASM auto-splitter: {fileName}");
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show(state?.Form, "The WASM Auto Splitter could not be activated. (" + ex.Message + ")", "Activation Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void DownloadFiles()
    {
        string compDir = ComponentManager.GetComponentsDirectory();
        Directory.CreateDirectory(compDir);

        foreach (string url in URLs)
        {
            if (string.IsNullOrWhiteSpace(url)) continue;
            string fileName = url[(url.LastIndexOf('/') + 1)..];
            string localPath = Path.GetFullPath(Path.Combine(compDir, fileName));

            try
            {
                DownloadSingleFile(url, localPath);

                if (url != URLs[0] && localPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    IComponentFactory factory = ComponentManager.LoadFactory<IComponentFactory>(localPath);
                    if (factory != null)
                    {
                        ComponentManager.ComponentFactories[fileName] = factory;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error($"Error downloading auto-splitter file from '{url}': {ex.Message}");
            }
        }

        if (Type == AutoSplitterType.Component && File.Exists(LocalPath))
        {
            IComponentFactory factory = ComponentManager.LoadFactory<IComponentFactory>(LocalPath);
            if (factory != null)
            {
                ComponentManager.ComponentFactories[Path.GetFileName(LocalPath)] = factory;
            }
        }
    }

    private static void DownloadSingleFile(string url, string destinationPath)
    {
        string tempLocalPath = destinationPath + "-temp";
        try
        {
            byte[] data = SharedHttp.GetByteArrayAsync(url).GetAwaiter().GetResult();
            File.WriteAllBytes(tempLocalPath, data);
            File.Copy(tempLocalPath, destinationPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempLocalPath))
                    File.Delete(tempLocalPath);
            }
            catch (Exception ex)
            {
                Log.Warning($"Failed to delete temp file '{tempLocalPath}': {ex.Message}");
            }
        }
    }

    public void Deactivate()
    {
        if (IsActivated)
        {
            try { Component.Dispose(); } catch (Exception ex) { Log.Error(ex); }
            Component = null;
            IsUsingAutoSplittingRuntime = false;
            ActiveRuntimeLabel = null;
        }
    }

    public AutoSplitter Clone()
    {
        return new AutoSplitter
        {
            Description = Description,
            Games = Games != null ? [.. Games] : [],
            URLs = URLs != null ? [.. URLs] : [],
            Type = Type,
            ShowInLayoutEditor = ShowInLayoutEditor,
            Component = Component,
            Factory = Factory,
            Website = Website,
            AutoSplittingRuntime = AutoSplittingRuntime == null ? null : new AutoSplittingRuntimeInfo
            {
                URL = AutoSplittingRuntime.URL,
                Description = AutoSplittingRuntime.Description,
                Website = AutoSplittingRuntime.Website
            }
        };
    }

    object ICloneable.Clone() => Clone();
}
