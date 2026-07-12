using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using RemoteNET.Common;
using RemoteNET.Internal.Reflection;

namespace RnetKit.Common
{
    public static class TypeNameUtils
    {
        public static string Normalize(MemberInfo mi)
        {
            switch (mi)
            {
                case FieldInfo fi:
                    return $"{Normalize(fi.FieldType)} {fi.Name}";
                case PropertyInfo pi:
                    return $"{Normalize(pi.PropertyType)} {pi.Name}";
                case EventInfo ei:
                    return $"{Normalize(ei.EventHandlerType)} {ei.Name}";
                case MethodInfo:
                case ConstructorInfo:
                    return NormalizeMethodBase(mi as MethodBase);
            }
            return mi.ToString();
        }

        public static string NormalizeMethodBase(MethodBase mi)
        {
            switch (mi)
            {
                case IRttiMethodBase rrmi:
                    return rrmi.UndecoratedSignature;
                case MethodInfo mtd:
                    string normalizedParams = Normalize(mtd.GetParameters());
                    return $"{Normalize(mtd.ReturnType)} {mtd.Name}({normalizedParams})";

            }
            return mi.ToString();
        }

        public static string Normalize(ParameterInfo[] pis)
        {
            string NormalizeParam(ParameterInfo pi)
            {
                return $"{Normalize(pi.ParameterType)} {pi.Name}";
            }
            return string.Join(", ", pis.Select(NormalizeParam));
        }

        public static string Normalize(Type t)
        {
            if (t == typeof(Int16))
                return "short";
            else if (t == typeof(UInt16))
                return "ushort";
            else if (t == typeof(Int32))
                return "int";
            else if (t == typeof(UInt32))
                return "uint";
            else if (t == typeof(Int64))
                return "long";
            else if (t == typeof(UInt64))
                return "ulong";
            else if (t == typeof(Double))
                return "double";
            else if (t == typeof(Single))
                return "float";
            else if (t == typeof(Decimal))
                return "decimal";
            else if (t == typeof(String))
                return "string";
            else if (t == typeof(Byte))
                return "byte";
            else if (t == typeof(Char))
                return "char";
            else if (t == typeof(Boolean))
                return "bool";
            else if (t == typeof(Object))
                return "object";
            else if (t == typeof(void))
                return "void";

            // For generic placeholders: T
            if (t.IsGenericParameter)
                return t.Name;
            // For IEnumerable`1
            if (t.IsGenericType)
                return NormalizeShort(t.Name);
            // For T[]
            if (t.FullName == null)
                return t.Name;

            return Normalize(t.FullName);
        }

        public static string NormalizeShort(string shortMangled)
        {
            // TODO: This function is a heurstic solution.
            // the real one should query the Type's generic params at the Diver and forward them.

            int backtickIndex = shortMangled.IndexOf('`');
            if (backtickIndex == -1)
                return shortMangled;

            if (shortMangled.Contains("`1"))
                return shortMangled.Replace("`1", "<T>");
            string argAmountStr = shortMangled.Substring(backtickIndex + 1);
            if (!int.TryParse(argAmountStr, out int argAmount))
            {
                return shortMangled;
            }

            string mainPart = shortMangled.Substring(0, backtickIndex);
            IEnumerable<string> madeUpGenericParamNames = Enumerable.Range(1, argAmount).Select(num => $"T{num}");
            return $"{mainPart}<{string.Join(", ", madeUpGenericParamNames)}>";
        }

        /// <summary>
        /// MainAssembly.MainType`1[[SubAssembly.SubTypeA, SubAssembly.AssemblyName, Version=6.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e],[SubAssembly.SubTypeB, SubAssembly.AssemblyName, Version=6.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e]]
        ///  to
        /// MainAssembly.MainType<SubAssembly.SubTypeA, SubAssembly.SubTypeB>
        /// </summary>
        public static string Normalize(string mangledName)
        {
            if (!mangledName.Contains('`'))
                return NormalizeSimpleTypeName(mangledName);

            return NormalizeMangledType(mangledName);
        }

        private static string NormalizeMangledType(string mangledName)
        {
            // Examples:
            // System.Threading.Tasks.Task`1[[System.Boolean, System.Private.CoreLib]] -> System.Threading.Tasks.Task<bool>
            // System.Collections.Generic.List`1[[System.Byte[], System.Private.CoreLib]] -> System.Collections.Generic.List<byte[]>
            // System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib],[System.Int32, System.Private.CoreLib]] -> System.Collections.Generic.Dictionary<string, int>
            int genericStart = mangledName.IndexOf("[[", StringComparison.Ordinal);
            if (genericStart == -1)
                return NormalizeSimpleTypeName(mangledName);

            int typeEnd = genericStart;
            int backtickIndex = mangledName.IndexOf('`');
            if (backtickIndex != -1)
                typeEnd = backtickIndex;
            string typeName = mangledName.Substring(0, typeEnd);

            int genericEnd = mangledName.LastIndexOf("]]", StringComparison.Ordinal);
            if (genericEnd == -1 || genericEnd <= genericStart)
                return NormalizeSimpleTypeName(typeName);

            string genericArguments = mangledName.Substring(genericStart + 2, genericEnd - (genericStart + 2));
            List<string> normalizedArgs = SplitTopLevelGenericArguments(genericArguments)
                .Select(NormalizeGenericArgument)
                .ToList();

            string suffix = mangledName.Substring(genericEnd + 2);
            return $"{NormalizeSimpleTypeName(typeName)}<{string.Join(", ", normalizedArgs)}>{suffix}";
        }

        private static List<string> SplitTopLevelGenericArguments(string genericArguments)
        {
            List<string> args = new List<string>();
            int depth = 0;
            int argStart = 0;

            for (int i = 0; i < genericArguments.Length; i++)
            {
                char c = genericArguments[i];
                if (c == '[')
                {
                    depth++;
                }
                else if (c == ']')
                {
                    depth--;
                    if (depth == 0 && i + 2 < genericArguments.Length && genericArguments[i + 1] == ',' && genericArguments[i + 2] == '[')
                    {
                        args.Add(genericArguments.Substring(argStart, i - argStart));
                        argStart = i + 3;
                    }
                }
            }

            if (argStart < genericArguments.Length)
                args.Add(genericArguments.Substring(argStart));

            return args;
        }

        private static string NormalizeGenericArgument(string argument)
        {
            string trimmed = argument.Trim();
            int assemblySeparator = FindTopLevelAssemblySeparator(trimmed);
            if (assemblySeparator != -1)
                trimmed = trimmed.Substring(0, assemblySeparator);
            return Normalize(trimmed);
        }

        private static int FindTopLevelAssemblySeparator(string typeArgument)
        {
            int depth = 0;
            for (int i = 0; i < typeArgument.Length; i++)
            {
                char c = typeArgument[i];
                if (c == '[')
                {
                    depth++;
                }
                else if (c == ']')
                {
                    depth--;
                }
                else if (c == ',' && depth == 0)
                {
                    return i;
                }
            }
            return -1;
        }

        private static string NormalizeSimpleTypeName(string typeName)
        {
            return typeName
                .Replace("System.Int16", "short")
                .Replace("System.UInt16", "ushort")
                .Replace("System.Int32", "int")
                .Replace("System.UInt32", "uint")
                .Replace("System.Int64", "long")
                .Replace("System.UInt64", "ulong")
                .Replace("System.Double", "double")
                .Replace("System.Single", "float")
                .Replace("System.Decimal", "decimal")
                .Replace("System.String", "string")
                .Replace("System.Byte", "byte")
                .Replace("System.Char", "char")
                .Replace("System.Boolean", "bool")
                .Replace("System.Object", "object")
                .Replace("System.Void", "void");
        }

        /// <summary>
        /// MainType<T1, T2> to MainType`2
        /// </summary>
        public static string DenormalizeShort(string demangledName)
        {
            int index = demangledName.IndexOf('<');
            if (index == -1)
                return demangledName;

            string genericPart = demangledName.Substring(index);
            int numGenericArgs = genericPart.Count(c => c == ',') + 1;
            return demangledName.Substring(0, demangledName.IndexOf('<')) + $"`{numGenericArgs}";
        }

    }
}