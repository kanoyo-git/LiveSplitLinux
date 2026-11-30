using LiveSplit.Linux.Native.Platform;
using LiveSplit.Options;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Xml;

namespace LiveSplit.Model;

public class AutoSplitterFactory
{
    public static AutoSplitterFactory Instance { get; protected set; }
    public IDictionary<string, AutoSplitter> AutoSplitters { get; set; }
    public bool IsInitialized { get; private set; }
    public bool IsLoading { get; private set; }
    public string LastError { get; private set; }

    public event Action RegistryLoaded;

    public const string AutoSplittersXmlUrl = "https://raw.githubusercontent.com/LiveSplit/LiveSplit.AutoSplitters/master/LiveSplit.AutoSplitters.xml";
    public const string AutoSplittersXmlFile = "LiveSplit.AutoSplitters.xml";

    private readonly object _initLock = new();

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LiveSplit-Linux/1.0");
        return client;
    }

    static AutoSplitterFactory()
    {
        Instance = new AutoSplitterFactory();
    }

    protected AutoSplitterFactory()
    {
    }

    public static string GetCacheFilePath() => Path.Combine(LinuxPaths.CacheDir, AutoSplittersXmlFile);

    public void Init()
    {
        bool notify = false;
        lock (_initLock)
        {
            if (AutoSplitters != null && AutoSplitters.Count > 0)
            {
                IsInitialized = true;
                return;
            }

            IsLoading = true;
            LastError = null;
            try
            {
                XmlDocument document = DownloadAutoSplitters();
                if (document != null)
                {
                    LoadFromXmlDocument(document);
                    IsInitialized = true;
                    notify = true;
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Log.Error(ex);
            }
            finally
            {
                IsLoading = false;
            }
        }

        if (notify)
        {
            RegistryLoaded?.Invoke();
        }
    }

    public void LoadFromXmlDocument(XmlDocument document)
    {
        var root = document?["AutoSplitters"];
        if (root == null) return;

        var dict = new Dictionary<string, AutoSplitter>(StringComparer.OrdinalIgnoreCase);
        foreach (XmlElement element in root.ChildNodes.OfType<XmlElement>())
        {
            try
            {
                AutoSplitter splitter = CreateFromXmlElement(element);
                if (splitter?.Games == null) continue;
                foreach (string game in splitter.Games)
                {
                    if (!string.IsNullOrWhiteSpace(game))
                    {
                        dict[game.Trim().ToLowerInvariant()] = splitter;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"Skipped malformed AutoSplitter XML entry: {ex.Message}");
            }
        }

        AutoSplitters = dict;
        IsInitialized = true;
        Log.Info($"Loaded {dict.Count} game entries from LiveSplit.AutoSplitters.xml");
    }

    public static AutoSplitter CreateFromXmlElement(XmlElement element)
    {
        string typeElementText = element["Type"]?.InnerText;
        string scriptTypeElementText = element["ScriptType"]?.InnerText;

        AutoSplitterType? autoSplitterType = null;
        if (typeElementText == "Component")
        {
            autoSplitterType = AutoSplitterType.Component;
        }
        else if (typeElementText == "Script")
        {
            autoSplitterType = scriptTypeElementText == "AutoSplittingRuntime"
                ? AutoSplitterType.AutoSplittingRuntimeScript
                : AutoSplitterType.Script;
        }

        if (!autoSplitterType.HasValue)
        {
            return null;
        }

        XmlElement runtimeElement = element["AutoSplittingRuntime"];
        AutoSplittingRuntimeInfo runtimeInfo = null;
        if (runtimeElement != null)
        {
            runtimeInfo = new AutoSplittingRuntimeInfo
            {
                URL = runtimeElement["URL"]?.InnerText,
                Description = runtimeElement["Description"]?.InnerText,
                Website = runtimeElement["Website"]?.InnerText
            };
        }

        return new AutoSplitter
        {
            Description = element["Description"]?.InnerText ?? string.Empty,
            URLs = [.. element["URLs"].ChildNodes.OfType<XmlElement>().Select(x => x.InnerText?.Trim()).Where(x => !string.IsNullOrEmpty(x))],
            Type = autoSplitterType.Value,
            Games = element["Games"].ChildNodes.OfType<XmlElement>().Select(x => (x.InnerText ?? "").Trim().ToLowerInvariant()).ToList(),
            ShowInLayoutEditor = element["ShowInLayoutEditor"] != null,
            Website = element["Website"]?.InnerText,
            AutoSplittingRuntime = runtimeInfo
        };
    }

    public AutoSplitter Create(string game)
    {
        if (AutoSplitters == null)
        {
            Init();
        }

        if (AutoSplitters != null && !string.IsNullOrWhiteSpace(game))
        {
            string key = game.Trim().ToLowerInvariant();
            if (AutoSplitters.TryGetValue(key, out AutoSplitter match))
            {
                // Return a fresh clone so each run owns its own activation lifecycle
                AutoSplitter clone = match.Clone();
                clone.Component = null;
                clone.Factory = null;
                return clone;
            }
        }

        return null;
    }

    protected XmlDocument DownloadAutoSplitters()
    {
        string cacheFile = GetCacheFilePath();
        var autoSplitters = new XmlDocument();

        try
        {
            string xmlContent = SharedHttp.GetStringAsync(AutoSplittersXmlUrl).GetAwaiter().GetResult();
            autoSplitters.LoadXml(xmlContent);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
                File.WriteAllText(cacheFile, xmlContent);
            }
            catch (Exception saveEx)
            {
                Log.Warning($"Could not cache LiveSplit.AutoSplitters.xml to '{cacheFile}': {saveEx.Message}");
            }
            return autoSplitters;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.Warning($"Failed to download LiveSplit.AutoSplitters.xml ({ex.Message}); trying local cache.");
        }

        string[] fallbacks =
        [
            cacheFile,
            Path.Combine(AppContext.BaseDirectory, AutoSplittersXmlFile),
            Path.GetFullPath(AutoSplittersXmlFile)
        ];

        foreach (string candidate in fallbacks)
        {
            try
            {
                if (File.Exists(candidate))
                {
                    autoSplitters.Load(candidate);
                    Log.Info($"Loaded cached AutoSplitters registry from '{candidate}'");
                    return autoSplitters;
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"Failed to load cached AutoSplitters XML '{candidate}': {ex.Message}");
            }
        }

        return null;
    }
}
