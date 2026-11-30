using LiveSplit.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace LiveSplit.ASL;

public class ASLMethod
{
    public ASLScript.Methods ScriptMethods { get; set; }
    public string Name { get; }
    public bool IsEmpty { get; }
    public Module Module { get; }

    private readonly dynamic _compiled_code;

    public ASLMethod(string code, string name = null, int scriptLine = 1)
    {
        if (code == null) throw new ArgumentNullException(nameof(code));
        if (scriptLine < 0) throw new ArgumentOutOfRangeException(nameof(scriptLine), "Must be positive.");

        Name = name;
        IsEmpty = string.IsNullOrWhiteSpace(code);
        code = code.Replace("return;", "return null;");

        string source = $$"""
            using System;
            using System.Buffers;
            using System.Collections.Generic;
            using System.Diagnostics;
            using System.Dynamic;
            using System.IO;
            using System.Linq;
            using System.Reflection;
            using System.Text;
            using System.Text.Json;
            using System.Text.Json.Nodes;
            using System.Text.RegularExpressions;
            using System.Threading;
            using System.Windows.Forms;

            using LiveSplit.ComponentUtil;
            using LiveSplit.Model;
            using LiveSplit.Options;

            public class CompiledScript
            {
                public string version;
                public double refreshRate;

                private void print(string s) => Log.Info(s);

                public dynamic Execute(LiveSplitState timer, dynamic old, dynamic current, dynamic vars, Process game, dynamic settings)
                {
                    var memory = game;
                    var modules = game != null ? game.ModulesWow64Safe() : null;

                    #line {{scriptLine}}
                    {{code}};

                    return null;
                }
            }
            """;

        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Debug,
            allowUnsafe: true);

        var compilation = CSharpCompilation.Create(
            $"ASLCompiledScript_{Guid.NewGuid():N}",
            [CSharpSyntaxTree.ParseText(source, encoding: System.Text.Encoding.UTF8)],
            options: compilationOptions,
            references: ScriptReferences);

        using var assemblyStream = new MemoryStream();
        using var pdbStream = new MemoryStream();

        EmitResult emitResult = compilation.Emit(
            assemblyStream,
            pdbStream,
            options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));

        if (!emitResult.Success)
        {
            throw new ASLCompilerException(this, ToCompilerErrors(emitResult.Diagnostics));
        }

        var assembly = Assembly.Load(assemblyStream.ToArray(), pdbStream.ToArray());
        Module = assembly.ManifestModule;

        Type type = assembly.GetType("CompiledScript");
        _compiled_code = Activator.CreateInstance(type);
    }

    public dynamic Call(LiveSplitState timer, ExpandoObject vars, ref string version, ref double refreshRate,
        dynamic settings, ExpandoObject old = null, ExpandoObject current = null, Process game = null)
    {
        _compiled_code.version = version;
        _compiled_code.refreshRate = refreshRate;
        dynamic ret;
        try
        {
            ret = _compiled_code.Execute(timer, old, current, vars, game, settings);
        }
        catch (Exception ex)
        {
            throw new ASLRuntimeException(this, ex);
        }

        version = _compiled_code.version;
        refreshRate = _compiled_code.refreshRate;
        return ret;
    }

    private static MetadataReference[] _scriptReferences;
    private static MetadataReference[] ScriptReferences => _scriptReferences ??= BuildScriptReferences();

    private static MetadataReference[] BuildScriptReferences()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var refs = new List<MetadataReference>();

        void TryAdd(string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && seen.Add(path))
            {
                try { refs.Add(MetadataReference.CreateFromFile(path)); }
                catch { }
            }
        }

        // An assembly from its file, or - in the single-file build, where bundled assemblies have no file
        // (Location is "") - from the metadata the runtime has mapped.
        unsafe void TryAddAssembly(Assembly assembly)
        {
            if (assembly == null || assembly.IsDynamic)
                return;
            if (!string.IsNullOrEmpty(assembly.Location) && File.Exists(assembly.Location))
            {
                TryAdd(assembly.Location);
                return;
            }
            if (!seen.Add("loaded:" + assembly.FullName))
                return;
            try
            {
                if (System.Reflection.Metadata.AssemblyExtensions.TryGetRawMetadata(assembly, out byte* blob, out int length))
                    refs.Add(AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((IntPtr)blob, length)).GetReference());
            }
            catch { }
        }

        // The .NET runtime: its own assemblies when they are files (a framework-dependent build). The
        // self-contained single-file release has none on disk and no list of them: there the .NET reference
        // assemblies the build put beside this component (Components/asl-ref) stand in for them.
        string[] runtime = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(File.Exists)
            .ToArray();
        if (runtime.Length > 0)
        {
            foreach (string path in runtime)
            {
                string file = Path.GetFileName(path);
                if (file.StartsWith("System.", StringComparison.Ordinal)
                    || file.StartsWith("Microsoft.CSharp", StringComparison.Ordinal)
                    || file.Equals("netstandard.dll", StringComparison.Ordinal)
                    || file.Equals("mscorlib.dll", StringComparison.Ordinal))
                {
                    TryAdd(path);
                }
            }

            TryAddAssembly(typeof(object).Assembly);
            TryAddAssembly(typeof(Enumerable).Assembly);
            TryAddAssembly(typeof(Process).Assembly);
            TryAddAssembly(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly);
            TryAddAssembly(typeof(System.Text.Json.JsonSerializer).Assembly);
        }
        else
        {
            string refDir = Path.Combine(Path.GetDirectoryName(typeof(ASLMethod).Assembly.Location) ?? AppContext.BaseDirectory, "asl-ref");
            if (Directory.Exists(refDir))
            {
                foreach (string path in Directory.GetFiles(refDir, "*.dll"))
                    TryAdd(path);
            }
        }

        // LiveSplit's own assemblies scripts use.
        TryAddAssembly(typeof(LiveSplitState).Assembly);
        TryAddAssembly(typeof(System.Windows.Forms.Keys).Assembly);
        TryAddAssembly(typeof(LiveSplit.Linux.Native.Process.LinuxProcessDiscovery).Assembly);

        return [.. refs];
    }

    private static CompilerErrorCollection ToCompilerErrors(IEnumerable<Diagnostic> diagnostics)
    {
        var errors = new CompilerErrorCollection();
        foreach (Diagnostic diagnostic in diagnostics)
        {
            if (diagnostic.Severity is not DiagnosticSeverity.Error and not DiagnosticSeverity.Warning)
                continue;

            FileLinePositionSpan span = diagnostic.Location.GetMappedLineSpan();
            errors.Add(new CompilerError
            {
                Line = span.IsValid ? span.StartLinePosition.Line + 1 : 0,
                Column = span.IsValid ? span.StartLinePosition.Character + 1 : 0,
                ErrorNumber = diagnostic.Id,
                ErrorText = diagnostic.GetMessage(),
                IsWarning = diagnostic.Severity == DiagnosticSeverity.Warning,
            });
        }

        return errors;
    }
}
