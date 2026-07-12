using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.CSharp.RuntimeBinder;
using RemoteNET;
using RemoteNET.Common;

namespace RemotenetTrace;

public static class FormattersRepo
{
    private const string RootFolder = "__rnet_formatters__";

    private static string Sanitize(string input)
    {
        return string.Join(string.Empty, input.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    }

    private static string GetActivePath(string typeFullName)
    {
        return Path.Combine(RootFolder, Sanitize(typeFullName) + ".cs");
    }

    private static string GetDisabledPath(string typeFullName)
    {
        return GetActivePath(typeFullName) + ".disabled";
    }

    public static string[] GetActiveFormatterTypeNames()
    {
        if (!Directory.Exists(RootFolder))
            return Array.Empty<string>();

        return Directory.GetFiles(RootFolder)
            .Where(f => !f.EndsWith(".disabled"))
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Select(sanitized => Unsanitize(sanitized))
            .ToArray();
    }

    private static string Unsanitize(string sanitized)
    {
        // Sanitize replaces invalid filename chars with '_'.
        // The most common .NET type name chars that get sanitized are: . + ` [ ] ,
        // We reverse by replacing '_' back with '.', which is the most common case.
        // If the type actually had '_' in its name, resolution will fail and we log it.
        return sanitized.Replace('_', '.');
    }

    public static void EnsureDisabledStub(string typeFullName)
    {
        string activePath = GetActivePath(typeFullName);
        string disabledPath = GetDisabledPath(typeFullName);

        if (File.Exists(activePath) || File.Exists(disabledPath))
            return;

        if (!Directory.Exists(RootFolder))
            Directory.CreateDirectory(RootFolder);

        File.WriteAllText(disabledPath, BuildDefaultScript(typeFullName));
    }

    public static bool TryCreateFormatter(string typeFullName, RemoteTypeBase type, out Func<object, string> formatter)
    {
        formatter = null;

        string activePath = GetActivePath(typeFullName);
        if (!File.Exists(activePath))
            return false;

        string script;
        try
        {
            script = File.ReadAllText(activePath);
        }
        catch
        {
            return false;
        }

        try
        {
            ScriptRunner<string> runner = Compile(script);
            formatter = obj => runner(new FormatterGlobals
            {
                App = ((DynamicRemoteObject)obj).__ra,
                Type = type,
                Instance = obj,
                TypeName = typeFullName
            }).GetAwaiter().GetResult() ?? string.Empty;
            return true;
        }
        catch (CompilationErrorException ex)
        {
            Debug.WriteLine($"Failed to compile formatter '{typeFullName}': {string.Join(Environment.NewLine, ex.Diagnostics)}");
            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load formatter '{typeFullName}': {ex}");
            return false;
        }
    }

    private static string BuildDefaultScript(string typeFullName)
    {
        return
            "// Available globals:\n" +
            "// App: RemoteApp instance\n" +
            "// Type: RemoteTypeBase singleton for this type\n" +
            "// Instance: DynamicRemoteObject being formatted\n" +
            "// TypeName: full type name used for this formatter\n\n" +
            $"$\"{typeFullName} (0x{{Instance.__ro.RemoteToken:x16}})\"\n";
    }

    private static ScriptRunner<string> Compile(string script)
    {
        List<MetadataReference> references = new List<MetadataReference>();
        references.Add(MetadataReference.CreateFromFile(typeof(Random).Assembly.Location));
        references.Add(MetadataReference.CreateFromFile(typeof(CSharpArgumentInfo).Assembly.Location));
        references.Add(MetadataReference.CreateFromFile(typeof(Pastel.ConsoleExtensions).Assembly.Location));
        references.Add(MetadataReference.CreateFromFile(typeof(System.Drawing.Color).Assembly.Location));
        var domain = AppDomain.CurrentDomain;
        foreach (Assembly assembly in domain.GetAssemblies())
        {
            try
            {
                if (!assembly.IsDynamic && File.Exists(assembly.Location))
                {
                    references.Add(MetadataReference.CreateFromFile(assembly.Location));
                }
            }
            catch
            {
                // Ignore
            }
        }

        string usings = "using System.Drawing;\r\n" +
                        "using System.Linq;\r\n" +
                        "using System;\n" +
                        "using Pastel;\n" +
                        "using Color = System.Drawing.Color;\n\n";

        string finalScript = usings + script;

        return CSharpScript.Create<string>(
                    code: finalScript,
                    options: ScriptOptions.Default.WithReferences(references.ToArray()),
                    globalsType: typeof(FormatterGlobals))
                .CreateDelegate();
    }
}
