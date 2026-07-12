# rnet-trace

A method tracing tool that allows real-time inspection of method calls in running processes.  
rnet-trace uses method hooks to intercept calls and execute customizable handler scripts (if specified) to format and display traced output.

## Overview

rnet-trace hooks into methods of a running .NET application and executes **dynamically-configurable C# scripts** to format and display how those methods are being called.  
Handlers are highly customizable, allowing you to tailor output formatting, filtering, and inspection logic to your needs.

## Handler System

### What Are Handlers?

A **handler** is a C# script that runs every time a hooked method is called. It has access to:
- The method's arguments
- The instance it's called on (for instance methods)
- Call context (class name, method name, parameter types, stack trace, elapsed time)
- A `StringBuilder` to format output

**Quick example:**
```csharp
Output.AppendLine($"{Context.MethodName} called with {Args.Length} arguments");
```

### Where Handlers Are Stored

Handlers are stored as plain text C# script files in the **`__rnet_handlers__/`** directory (created relative to the rnet-trace executable location).

**File naming scheme:**
```
__rnet_handlers__/{sanitized_unique_id}
```

Where `unique_id` is constructed from:
- Class name
- Method name  
- Number of arguments

**Example paths:**
```
__rnet_handlers__/System_Text_StringBuilder_Append_1        (Append with 1 arg)
__rnet_handlers__/System_Text_StringBuilder_Append_0        (Append with 0 args)
__rnet_handlers__/MyApp_Foo_Bar_2                           (MyApp.Foo.Bar with 2 args)
```

Invalid filename characters (`.`, `:`, `(`, `)`, etc.) are replaced with underscores for safe filesystem storage.

### Handler Content

Handlers are executable C# code snippets. There are two scenarios:

#### Auto-Generated Handlers (Default)

If a handler file doesn't exist when a method is first hooked, `HandlersRepo.Get()` automatically generates a default template containing:

1. **Documentation comments** listing all available global variables
2. **Default formatting code** that displays:
   - Elapsed time since tracing started (in milliseconds)
   - Class name (formatted with color)
   - Method name with parameter list (formatted with color)
   - Instance value (for non-static methods)
   - All argument values (with error handling)

This default handler is written to disk so you can inspect and customize it.

#### Custom Handlers

You can edit any handler file to customize its behavior. Changes take effect on the **next call** to that method—no recompilation needed. For example, you might:
- Add extra logging or filtering logic
- Format output differently
- Inspect object properties in detail
- Write to external logs
- Skip output for certain conditions

### Available Variables in Handlers

Every handler script has access to the `HandlerGlobals` context:

```csharp
// The remote application instance
public RemoteApp App { get; set; }

// Code execution context metadata
public TraceContext Context { get; set; }

// The 'this' instance for the hooked method (null for static methods)
public dynamic Instance { get; set; }

// Array of method arguments
public dynamic[] Args { get; set; }

// StringBuilder where you write formatted output
public StringBuilder Output { get; set; }
```

#### TraceContext Properties

```csharp
public string StackTrace { get; }                    // Full call stack
public DateTime StartTime { get; }                   // When tracing began
public string ClassName { get; }                     // Full class name
public string MethodName { get; }                    // Method name only
public MethodParameter[] Parameters { get; }         // The Method's decalred parameter metadata (not the concrete arguments passed in a specific call)
```

#### MethodParameter Structure

```csharp
public class MethodParameter
{
	public string Type { get; }         // Full type name (e.g., "System.String")
	public string Name { get; }         // Parameter name (e.g., "value")

	public override string ToString()   // Returns "Type Name" format
}
```

### Auto-Imported Namespaces

Handler scripts automatically have these namespaces imported (no `using` statements needed):
- `System`
- `System.Drawing`
- `System.Linq`
- `Pastel` (for colored console output)
- `Color = System.Drawing.Color`

All assemblies currently loaded in the AppDomain are available for compilation.

## Example: Custom Handler

Here's what a custom handler might look like. Suppose you want to trace `System.Text.StringBuilder.Append()`:

**File:** `__rnet_handlers__/System_Text_StringBuilder_Append_1`

```csharp
// Simple case: Only log if argument length > 100
if (Args[0]?.ToString().Length > 100)
{
	Output.AppendLine($"[LARGE STRING] Appending {Args[0]?.ToString().Length} chars");
	Output.AppendLine($"  Value: {Args[0]?.ToString().Substring(0, 50)}...");
}
else
{
	Output.AppendLine($"[StringBuilder.Append] {Args[0] ?? "null"}");
}
```

**File:** `__rnet_handlers__/MyApp_ProcessData_3`

```csharp
// Complex case: Log with parameters and instance state
Output.AppendLine($"Processing with params:");
for (int i = 0; i < Context.Parameters.Length; i++)
{
	Output.AppendLine($"  {Context.Parameters[i].Name} = {Args[i] ?? "null"}");
}

if (Instance != null)
{
	try
	{
		Output.AppendLine($"Instance state: {Instance.ToString()}");
	}
	catch (Exception ex)
	{
		Output.AppendLine($"(!) Could not read instance: {ex.Message}");
	}
}
```

## Formatter System

Formatters are standalone C# scripts used to control how a specific remote type is displayed when its `ToString()` is needed.

### What Are Formatters?

A **formatter** is a C# script tied to one resolved remote type. It has access to:
- The remote app instance
- The remote type singleton for that type
- The current `DynamicRemoteObject`
- The type name used to identify the formatter

**Tiny example:**
```csharp
$"{TypeName} (0x{Instance.__ro.RemoteToken:x16})"
```

### Where Formatters Are Stored

Formatters are stored as plain text C# script files in the **`__rnet_formatters__/`** directory (created relative to the rnet-trace executable location).

**File naming scheme:**
```
__rnet_formatters__/{sanitized_type_name}
```

For every resolved type, rnet-trace creates a disabled starter file first:
```
__rnet_formatters__/System_Text_StringBuilder.disabled
```

Remove the `.disabled` suffix to activate the formatter.

Invalid filename characters (`.`, `:`, `(`, `)`, etc.) are replaced with underscores for safe filesystem storage.

### Formatter Content

Formatters are executable C# code snippets that return a string.

#### Auto-Generated Formatters (Default)

If a resolved type has no formatter file yet, rnet-trace generates a disabled template containing:

1. **Documentation comments** listing all available global variables
2. **A safe default expression** that identifies the type and instance token

The file is created with a `.disabled` suffix so it is ignored until you choose to enable it.

#### Custom Formatters

You can edit any formatter file to customize how that type prints. Once enabled, it is used whenever `ToString()` is requested for that type through RemoteNET.

### Available Variables in Formatters

Every formatter script has access to the `FormatterGlobals` context:

```csharp
// The remote application instance
public RemoteApp App { get; set; }

// The remote type singleton for this formatter
public RemoteTypeBase Type { get; set; }

// The current remote object being formatted
public dynamic Instance { get; set; }

// The type name used to identify the formatter
public string TypeName { get; set; }
```

### Example: Custom Formatter

Here's a very small formatter for `System.Text.StringBuilder`:

**File:** `__rnet_formatters__/System_Text_StringBuilder`

```csharp
$"StringBuilder len={Instance.Length}"
```

## Usage Tips

1. **Inspect Default Handlers** - After the first call to a hooked method, inspect the auto-generated handler in `__rnet_handlers__/` to understand the default template
2. **Incremental Customization** - Start with small changes to handlers; test with each method call
3. **Error Handling** - Handlers should include try-catch blocks when accessing dynamic properties, as they might fail
4. **Performance** - Complex handlers run on every call; keep logic tight if performance matters
5. **Colored Output** - Use `Pastel` to colorize output: `"text".Pastel(Color.FromArgb(255, 0, 0))`
6. **Threading** - The framework automatically adds threading visual prefixes; use `Context.StackTrace` if you need manual thread tracking

## Code Structure

| File | Purpose |
|------|---------|
| `TraceProgram.cs` | Entry point; parses CLI options, hooks methods, executes handlers |
| `HandlersRepo.cs` | Manages handler retrieval, generation, and compilation using Roslyn |
| `HandlerGlobals.cs` | Defines the global variables available to handler scripts |
| `FormattersRepo.cs` | Manages formatter stub generation and compilation using Roslyn |
| `FormatterGlobals.cs` | Defines the global variables available to formatter scripts |
| `TraceContext.cs` | Encapsulates metadata about the hooked method call |
| `CSharpStringsConverter.cs` | Utility for converting C# string representations |

## Building & Running

See the parent solution's documentation for build instructions. rnet-trace is a CLI tool that requires:
- A target .NET/MSVC process to attach to. Use `-u` for MSVC targets.
- Method queries (via `-i` flag or `-l` with a file)
- Optional include/exclude filters

Example:
```bash
rnet-trace -t notepad -i "System.Text.StringBuilder.Append"
```

This will hook all `Append` methods in the target `notepad` process and display traced calls with auto-generated handlers (which you can then customize in `__rnet_handlers__/`).

You can also hook all methods in a class:
```bash
rnet-trace -t notepad -i "System.Text.StringBuilder.*"
```

But since that might give problematic results with ctors/dtors/GetHashCode/etc, you should prefer using some keyword(s) with the wildcards:
```bash
rnet-trace -t notepad -i "System.Text.StringBuilder.Append*"
// Will catch all "Append(...)" and "AppendFormat(...)" overloads
```