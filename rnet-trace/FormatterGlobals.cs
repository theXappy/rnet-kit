using RemoteNET;
using RemoteNET.Common;

namespace RemotenetTrace;

public class FormatterGlobals
{
    public RemoteApp App { get; set; }
    public RemoteTypeBase Type { get; set; }
    public dynamic Instance { get; set; }
    public string TypeName { get; set; }
}
