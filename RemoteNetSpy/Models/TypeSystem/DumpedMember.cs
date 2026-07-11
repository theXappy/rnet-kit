using RemoteNET.Common;
using RemoteNET.Internal.Reflection;
using RemoteNET.Internal.Reflection.DotNet;
using System.Diagnostics;
using System.Reflection;

namespace RemoteNetSpy.Models;

[DebuggerDisplay("DumpedMember: {RawName}")]
public class DumpedMember
{
    public MemberInfo MemberInfo { get; set; }

    public DumpedMember(MemberInfo mi)
    {
        MemberInfo = mi;
    }

    public string MemberType => MemberInfo.MemberType.ToString();
    public string RawName
    {
        get
        {
            if (MemberInfo is RemoteRttiMethodInfo rttiMethod)
                return rttiMethod?.MangledName;
            if (MemberInfo is RemoteMethodInfo dotnetMethod)
                return dotnetMethod.ToString();
            return null;
        }
    }

    // This one has generic args normalized from [[System.Byte, ... ]] to <System.Byte>
    public string NormalizedName => (MemberInfo as IRttiMethodBase)?.UndecoratedSignature ?? MemberInfo.Name;
}