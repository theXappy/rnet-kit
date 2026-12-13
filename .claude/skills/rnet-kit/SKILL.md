---
name: rnet-kit
description: Inspect and drive a running Windows process (native C++/MSVC or .NET) with the rnet-kit / RemoteNET toolkit - list types, find live object instances, read/write memory, construct objects, call methods (instance or static) and hook functions inside the target. Use when asked to reverse-engineer, introspect, or invoke code inside a live process on this machine.
---

# rnet-kit: live-process introspection and invocation

rnet-kit injects a "diver" into a target process and exposes it through the **RemoteNET** C# API.
Think of it as Frida with C# instead of JS, plus first-class knowledge of C++ RTTI types
(classes, vtables, methods by demangled name) and .NET types.

Compiled tools: `C:\git\rnet-kit\dist\kit\` (run them from there; they need the DLLs next to them).

## The one workflow to use: write a C# script, run it once

The CLI tools (`rnet-dump`, `rnet-mem`, ...) are fine for quick looks, but **anything non-trivial
(calling methods, following pointers, building arguments) should be a C# script** run by `rnet-repl`:

```powershell
C:\git\rnet-kit\dist\kit\rnet-repl.exe --eval-file C:\path\to\step1.csx
```

- Write a **new, self-contained script per step**. Put every value (PID, addresses, paths) directly in
  the code — there is no argument passing, and you don't need any.
- `using RemoteNET; using RemoteNET.Access;` and `Process` (= `System.Diagnostics.Process`) are
  pre-imported. Put any other `using` lines **at the very top of the script file** (C# requires usings
  before any statement — move them up when you combine recipes below).
- Output: anything you `Console.WriteLine`. The value of a trailing expression is also printed.
  Compile errors print `(line,col): error ...` to stderr; runtime exceptions print only their message.
  **Wrap each step in `try { ... } catch (Exception e) { Console.WriteLine("STEP X: " + e); }`** so you
  see which statement failed and the full stack.
- Use verbatim strings for Windows paths: `@"C:\temp\out.bin"`. Inside `$"..."` wrap a `?:` in parentheses.
- Always run with a timeout (e.g. 300s). A normal script finishes in a few seconds. The tools have no
  timeout flag; from PowerShell use a job:
  `$j = Start-Job { & C:\git\rnet-kit\dist\kit\rnet-repl.exe --eval-file C:\path\step1.csx 2>&1 }; if (Wait-Job $j -Timeout 300) { Receive-Job $j } else { Stop-Job $j; "TIMEOUT" }`
net-kit\dist\kit
net-repl.exe --eval-file C:\path\step1.csx 2>&1 }; if (Wait-Job $j -Timeout 300) { Receive-Job $j } else { Stop-Job $j; "TIMEOUT" }`
- End scripts with `app.Dispose()`. **Dispose only detaches**; the diver stays alive for your next
  script. Never call `app.KillDiver()` unless asked to.
- Native memory you allocate or objects you construct in the target **persist between scripts**
  (they are plain native allocations). You can create something in step 1 and use its address in step 2.
- The **first** script after the diver gets injected occasionally fails with a spurious
  `NullReferenceException`; just rerun it.

## Connecting

```csharp
var app = RemoteAppFactory.Connect(Process.GetProcessById(1234), RuntimeType.Unmanaged); // native C++ target
// RuntimeType.Managed for .NET targets (or the .NET side of a mixed process)
```

- **Always connect by PID.** Name lookup fails when several processes match (e.g. "MyApp" also matches
  "MyAppTray") and the diver may create thread-less "hollow snapshot" clones of the target with the
  same name. Get PIDs with `rnet-ps.exe`: pick the row whose status shows `[Diver Injected]` /
  `[Unmanaged Diver Injected]`, never one marked "Hollow Snapshot". (`rnet-ps` writes one big block;
  to filter it in PowerShell use `rnet-ps.exe | Out-String -Stream | Select-String MyApp`.)
- `rnet-ps`'s ".NET" column shows the injected diver's runtime for native targets (e.g. `net6.0-windows`
  for a native app). Trust the task description / module list over that column.
- First connection injects the diver (a few seconds). Later connections reuse it.
- Sandboxed (UWP/packaged) apps are reached through `Lifeboat.exe` helper processes listening on ports
  PID and PID+2. Don't kill them.

## Native (C++) names

| Thing | Format | Example |
|---|---|---|
| Type | `module.dll!Namespace::Class` | `libFoo.dll!Foo::Document` |
| Type query (wildcards) | `*` anywhere | `*!Foo::Document`, `*Document*`, `Foo::Document` (all modules) |
| `GetRemoteType` | `(typeName, module)` | `app.GetRemoteType("Foo::Document", "libFoo.dll")` |
| Method identity | mangled MSVC name (`MethodInfo.ToString()`) | `?Save@Document@Foo@@QEAA_NPEBVString@2@@Z` |
| Constructor identity | `((RemoteNET.Common.IRttiMethodBase)ctor).MangledName` | `??0Document@Foo@@QEAA@XZ` |

The same class name often exists in several modules (each module that uses a class has its own RTTI
copy). Methods and instances usually belong to the module that *implements* the class; if one module's
type has no useful methods, try the same class name in the other modules.

## Recipes

All recipes assume these lines at the top of the script:
```csharp
using System.Reflection;
using System.Text;
var app = RemoteAppFactory.Connect(Process.GetProcessById(1234), RuntimeType.Unmanaged);
var all = (BindingFlags)0xffff;   // everything: instance + static, public + non-public
```

### Find types and list their methods and constructors
```csharp
foreach (var c in app.QueryTypes("*!Foo::Document*"))
    Console.WriteLine($"{c.Assembly} | {c.TypeFullName} | vtable=" + (c.MethodTable is ulong vt ? $"0x{vt:X}" : "NONE"));

var t = app.GetRemoteType("Foo::Document", "libFoo.dll");
foreach (var m in t.GetMethods(all))
    Console.WriteLine($"{(m.IsStatic ? "static " : "")}{m.ReturnType?.Name} {m.Name}(" +
        string.Join(", ", m.GetParameters().Select(p => p.ParameterType?.Name)) + $")   {m}");
foreach (var c in t.GetConstructors(all))   // constructors are NOT in GetMethods()
    Console.WriteLine($"ctor({string.Join(", ", c.GetParameters().Select(p => p.ParameterType?.Name))})   " +
        ((RemoteNET.Common.IRttiMethodBase)c).MangledName);
```
- `GetParameters()` excludes `this`. (Display strings are different: `rnet-dump members` and
  `ConstructorInfo.ToString()` show constructors as `Void Foo(Foo*)` — that `Foo*` *is* `this`.
  Select constructors by mangled name to avoid confusion.)
- **Member lists can be incomplete.** They come from the diver's RTTI/export analysis; some exported
  functions of a class may not be attributed to it. When you need certainty, read the module's export
  table directly (Python `pefile` is installed: `pefile.PE(path).DIRECTORY_ENTRY_EXPORT.symbols`).
  `rnet-dump members -t PID -u -q "module.dll!Ns::Class"` prints the same list as the API.

### Find live instances (heap/vtable scan)
```csharp
foreach (var o in app.QueryInstances("libFoo.dll!Foo::Document", false))
    Console.WriteLine($"0x{o.Address:X} {o.TypeFullName}");
```
- Scans all committed memory for the class's **vtable**; takes ~1s.
- **Classes without a vtable (printed as `vtable=NONE` / `[null]`) can never be found this way** — the
  result is silently empty. Find those through whoever owns them: an `*InstanceManager`/`*Registry`
  static, a getter on a parent object, or a hook on the function that creates/uses them.
- 0 results for a class *with* a vtable means no such object exists right now (objects are often created
  lazily, e.g. only when a document is opened). Subclasses have their own vtable: query them too.
- **A hit can be stale** (a freed object whose memory still holds the vtable). Before calling methods on
  it, check it looks alive: re-read `app.Marshal.ReadQword(addr)` == vtable, sanity-check fields, and
  prefer objects reachable from a live owner.

### Call an instance method on an object at a raw address
```csharp
var t = app.GetRemoteType("Foo::Document", "libFoo.dll");
// Pick the overload explicitly: by mangled name (or by parameter count/types).
MethodInfo save = t.GetMethods(all).Single(m => m.ToString() == "?Save@Document@Foo@@QEAA_NPEBVString@2@@Z");
ulong docAddr = 0x1A96F734F10, strAddr = 0x1A96F000000;
object ret = save.Invoke(new IntPtr((long)docAddr), new object[] { strAddr });
bool ok = ret != null && ((ulong)(UIntPtr)ret & 0xFF) != 0;   // bool return: low byte only
```
- `this` = `new IntPtr((long)address)`. Static methods: `m.Invoke(null, args)`.
- **Always invoke through a `MethodInfo`/`ConstructorInfo` you picked**, not through
  `dynamic`/`Dynamify()`: the dynamic path only knows the plain name and fails when overloads have
  the same argument count.

### Arguments and return values (native)
- Integers: pass `int`/`long`/`ulong`/`bool` as needed — every non-float argument is widened to a
  64-bit register value, so width rarely matters on x64. Floats/doubles: pass `float`/`double`.
- Pointers: pass as `ulong` (`nuint`/`UIntPtr`/`IntPtr` also work).
- Return values:
  - Scalars and unknown pointers come back as `UIntPtr` (a raw 64-bit register): `(ulong)(UIntPtr)ret`.
  - **`bool` returns: use only the low byte** — `((ulong)(UIntPtr)ret & 0xFF) != 0`. Upper bits are garbage.
  - A returned pointer to a known class comes back as a `DynamicUnmanagedRemoteObject`; get its address
    with `((RemoteNET.DynamicRemoteObject)ret).__ro.RemoteToken`.
  - `void` returns `null`. Float/double returns are not supported.

### Memory: read, write, allocate, strings
`Marshal` addresses: `Read`/`Write` take `IntPtr`; `ReadQword`/`WriteQword` take `ulong`.
```csharp
var M = app.Marshal;
ulong addr = 0x1A96F734F10;
byte[] bytes = M.Read(new IntPtr((long)addr), 0x40);     // raw read
ulong q = M.ReadQword(addr);                             // 8-byte read (e.g. vtable ptr at offset 0)
nint buf = M.AllocHGlobalZero(0x200);                    // zeroed native buffer in the target
M.Write(bytes, 0, buf, bytes.Length);
M.WriteQword((ulong)buf, 0x1234);
nuint wstr = M.CreateRemoteString(@"C:\temp\x", Encoding.Unicode); // wchar_t* (UTF-16, NUL-terminated)
nuint astr = M.CreateRemoteString("abc");                // char* (ASCII)
Type tOfObj = app.GetRemoteType((long)M.ReadQword(addr)); // identify an object by its vtable
M.FreeHGlobal(buf);
```
For a hex dump from the shell: `rnet-mem.exe read -t <PID> -u -a 0x<addr> -n 128 --resolve-vftables`
(`-n` is decimal).

### Construct a native object yourself
Don't use `app.Activator` for native types. Allocate a generous zeroed buffer and invoke the
constructor (from `GetConstructors`) with `this` = buffer, then any init method the class needs:
```csharp
var strT = app.GetRemoteType("Foo::String", "libFoo.dll");
nint obj = app.Marshal.AllocHGlobalZero(0x200);   // bigger than the object: safe
ConstructorInfo ctor = strT.GetConstructors(all).Single(c => c.GetParameters().Length == 0);
ctor.Invoke(obj, new object[0]);                 // returns the object; obj now has its vtable
nuint text = app.Marshal.CreateRemoteString(@"C:\temp\out.bin", Encoding.Unicode);
MethodInfo construct = strT.GetMethods(all).Single(m => m.ToString() == "<mangled Construct(const wchar_t*)>");
construct.Invoke(obj, new object[] { (ulong)text });
// pass the object on as (ulong)obj
```
Many classes use two-phase init: a trivial C++ constructor plus a `Construct(...)`/`Init(...)` method
that does the real work and returns a bool. Call both.

### Hook a function (observe calls)
```csharp
using ScubaDiver.API.Hooking;   // goes at the top of the file
MethodInfo target = t.GetMethods(all).Single(m => m.ToString() == "<mangled name>");
app.HookingManager.HookMethod(target, HarmonyPatchPosition.Prefix,
    (HookContext ctx, dynamic instance, dynamic[] args, ref dynamic ret) =>
        Console.WriteLine($"called on {instance} arg0={args[0]}"));
System.Threading.Thread.Sleep(TimeSpan.FromSeconds(60)); // hooks live only while the script runs
```
**Hooks are the riskiest operation - a bad hook kills the target with no way to recover.**
- **Never hook variadic functions** (printf-style; the mangled name ends in `ZZ`, e.g.
  `?Log@@YAXPEBDZZ`) — this has crashed the target.
- Hook as few functions as possible, keep callbacks short (the target thread waits for your process),
  and don't hook hot paths (allocators, logging, string helpers).
- Prefer reading state over hooking. To learn what a function does, disassemble it instead (below).

Quick tracing without a script: `rnet-trace.exe -t <PID> -u -i "libFoo.dll!Foo::Document.Save*"`
(runs until killed; run it in the background with a timeout). Same rules apply.

### Read native code (disassembly)
Argument order, preconditions and failure reasons of native functions are often only visible in the
code. Python with `pefile` + `capstone` is installed: load the DLL from disk (`Process.Modules` /
`rnet-dump domains` give the paths), find the export by mangled name, disassemble from its RVA, and
resolve call targets against the export/import tables. Log format strings referenced by a function
(`lea rcx, [rip+...]` → read the string) are a great hint for parameter meaning.

## Finding the right class

- Search broadly (`*Doc*`, `*Model*`) across **all** modules first: apps often carry several parallel
  class families (legacy + current) under different names in different DLLs. Prefer classes that have a
  vtable, rich methods, and an `*InstanceManager`/registry — a vtable-less class with a promising name
  is often a legacy red herring.
- List the target's modules with `(Get-Process -Id <PID>).Modules | select ModuleName,FileName`.
- WinRT / .NET Native "glue" classes usually show only `sub_xxxx` methods: they forward arguments
  opaquely, so disassembling them rarely reveals argument values. Use logs or the native callee instead.

## When the object you need doesn't exist yet

Apps create document/model objects lazily. If nothing is loaded:
0. **Grep the app's own log files first** (e.g. `%LOCALAPPDATA%\Packages\<pkg>\LocalState\Logs`, or
   the app folder): wrappers often log the exact arguments they pass to native loaders (sizes, modes,
   flags) — values you cannot guess from disassembly.
1. Look for the app's own registries: `*InstanceManager`, `*Manager::Find*`, `Get*Instance` statics.
   Before creating a new object, check whether the app already has one for that resource (many apps
   refuse to open the same file twice, and the refusal is silent - a `false` return).
2. Find how the app itself loads it: disassemble the UI/glue layer's call sites of the load function to
   learn the exact arguments it passes.
3. Check prerequisites (SDK/initialization calls, cache directories) before calling a loader. SDK-style
   loaders commonly take an app/cache directory as well as the file path - for packaged apps that is
   usually the package's `LocalState` folder.
4. Construct the object (see recipe), call its load method, check the bool result, then use it.

## Shell tools (quick looks)

| Tool | Use |
|---|---|
| `rnet-ps.exe` | List processes + diver status. Find the PID. |
| `rnet-dump.exe types -t PID -u -q "<query>"` | Types matching a query (+ vtable address). Keep queries narrow. |
| `rnet-dump.exe members -t PID -u -q "<module!Type>"` | Members of one type (mangled names). |
| `rnet-dump.exe heap -t PID -u -q "<module!Type>"` | Live instances (addresses). |
| `rnet-mem.exe read/write` | Hex dump / patch memory. |
| `rnet-trace.exe` | Hook + print calls (long-running). |
| `rnet-repl.exe --eval-file x.csx` | Everything else (preferred). |

`-u` = native (unmanaged) target. Omit it for .NET. The tools take a PID for `-t`.

## Troubleshooting

- **"Registering our current app as a client in the Diver failed ... UnmanagedState=Corpse"** - the
  native diver in the target stopped. Check `rnet-ps` and that the `Lifeboat.exe <PID> 2` helper is
  running for sandboxed apps. Report it rather than restarting the user's app on your own.
- **"AutoResetEvent was signaled but a response wasn't found"** or connection errors right after a
  risky call - check whether the target is still alive (`Get-Process -Id <PID>`) before retrying.
- **"Couldn't find method ... none takes N args"** - wrong argument count (the message lists candidates).
- **"Too many matches"** - you invoked by plain name; pick the `MethodInfo` (mangled name) instead.
- **Writing files from a sandboxed (UWP/packaged) target** - the target process may only be allowed to
  write inside its own package folders (`%LOCALAPPDATA%\Packages\<pkg>\LocalState`, `TempState`).
  If a save-style call fails or produces nothing, write there and copy the file out afterwards.
- A call that crashes the target is unrecoverable - double-check `this`, argument counts and pointer
  validity (read the vtable at `this` and resolve it with `GetRemoteType((long)vt)`) before invoking.

## Rules of engagement

- Don't kill/restart the target or the Lifeboat helpers unless the user asked.
- Prefer read-only exploration first. Only invoke methods whose effect you understand; never call
  methods that modify/delete the user's data unless that is the task.
- Put outputs in a temp/scratch directory, not inside the user's data folders (unless the sandbox
  forces you to - then copy out and clean up).
