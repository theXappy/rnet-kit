using RemoteNET;
using RemoteNET.Common;
using RemoteNET.Internal.Reflection;
using RemoteNET.RttiReflection;
using rnet_class_dump.Models;
using Scriban;
using Scriban.Runtime;
using ScubaDiver.API.Utils;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Text;

namespace rnet_class_dump
{
    internal class ClassDumper
    {
        private bool _isVerbose;

        // Scriban template cache
        private static readonly Lazy<Template> _baseHelperTemplate = new(() =>
            Template.Parse(GetEmbeddedTemplate("BaseHelperClass.scriban")));
        private static readonly Lazy<Template> _globalAppHelperTemplate = new(() =>
            Template.Parse(GetEmbeddedTemplate("GlobalAppHelperClass.scriban")));
        private static readonly Lazy<Template> _mangledNameAttributeTemplate = new(() =>
            Template.Parse(GetEmbeddedTemplate("MangledNameAttribute.scriban")));
        private static readonly Lazy<Template> _originalFullTypeNameAttributeTemplate = new(() =>
            Template.Parse(GetEmbeddedTemplate("OriginalFullTypeNameAttribute.scriban")));
        private static readonly Lazy<Template> _classWrapperTemplate = new(() =>
            Template.Parse(GetEmbeddedTemplate("ClassWrapper.scriban")));

        public void LogVerbose(string message)
        {
            if (_isVerbose)
                Console.Error.WriteLine(message);
        }
        public void LogError(string message)
        {
            Console.WriteLine(message);
        }

        public ClassDumper(bool isVerbose)
        {
            _isVerbose = isVerbose;
        }

        public int DumpClasses(string[] filters, string targetProcess, bool unmanaged)
        {
            RemoteApp app;
            try
            {
                LogVerbose($"Placeholder: Connecting to target '{targetProcess}'...");
                app = Common.Connect(targetProcess, unmanaged);
            }
            catch (Exception ex)
            {
                LogError($"Error connecting to target: {ex.Message}");
                return 1;
            }

            LogVerbose($"Dumping classes from target '{targetProcess}'");
            LogVerbose($"Dumping from '{targetProcess}' with those filters:");
            foreach (string filter in filters)
            {
                LogVerbose($"  - {filter}");
            }

            try
            {
                return DumpClassesInternal(app, filters);
            }
            catch (Exception ex)
            {
                LogError($"Error reading filters or querying types: {ex.Message}");
                Debugger.Launch();
                return 1;
            }
        }

        // Extracted for testability
        private int DumpClassesInternal(RemoteApp app, string[] filters)
        {
            // Get app data path
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            // Create a new temporary directory to dump all classes into
            string tempDir = Path.Combine(localAppData, "RemoteNetSourceGenCache", "RnetClassDump");
            Directory.CreateDirectory(tempDir);

            // Write the helper class
            string helperClassFileName = Path.Combine(tempDir, "__RemoteNET_Obj_Base.cs");
            if (!File.Exists(helperClassFileName) || new FileInfo(helperClassFileName).Length == 0)
            {
                StringBuilder helperClassBuilder = new StringBuilder();
                WriteHelperClass(helperClassBuilder);
                File.WriteAllText(helperClassFileName, helperClassBuilder.ToString());
            }
            Console.WriteLine($"__RemoteNET_Obj_Base|{helperClassFileName}");

            // Write the global app helper class
            string globalAppHelperFileName = Path.Combine(tempDir, "__RemoteNET_Global_App.cs");
            if (!File.Exists(globalAppHelperFileName) || new FileInfo(globalAppHelperFileName).Length == 0)
            {
                StringBuilder globalAppHelperBuilder = new StringBuilder();
                WriteGlobalAppHelperClass(globalAppHelperBuilder);
                File.WriteAllText(globalAppHelperFileName, globalAppHelperBuilder.ToString());
            }
            Console.WriteLine($"__RemoteNET_Global_App|{globalAppHelperFileName}");

            // Write the mangled name attribute class
            string mangledNameAttributeFileName = Path.Combine(tempDir, "__RemoteNET_MangledNameAttribute.cs");
            if (!File.Exists(mangledNameAttributeFileName) || new FileInfo(mangledNameAttributeFileName).Length == 0)
            {
                StringBuilder mangledNameAttributeBuilder = new StringBuilder();
                WriteMangledNameAttribute(mangledNameAttributeBuilder);
                File.WriteAllText(mangledNameAttributeFileName, mangledNameAttributeBuilder.ToString());
            }
            Console.WriteLine($"__RemoteNET_MangledNameAttribute|{mangledNameAttributeFileName}");

            // Write the original full type name attribute class
            string originalFullTypeNameAttributeFileName = Path.Combine(tempDir, "__RemoteNET_OriginalFullTypeNameAttribute.cs");
            if (!File.Exists(originalFullTypeNameAttributeFileName) || new FileInfo(originalFullTypeNameAttributeFileName).Length == 0)
            {
                StringBuilder originalFullTypeNameAttributeBuilder = new StringBuilder();
                WriteOriginalFullTypeNameAttribute(originalFullTypeNameAttributeBuilder);
                File.WriteAllText(originalFullTypeNameAttributeFileName, originalFullTypeNameAttributeBuilder.ToString());
            }
            Console.WriteLine($"__RemoteNET_OriginalFullTypeNameAttribute|{originalFullTypeNameAttributeFileName}");

            // Collect all type candidates
            List<RemoteTypeBase> queriedTypes = GetTypesToDump(filters, app);

            // Recursively resolve all 

            string list = string.Join("\n", queriedTypes.Select(t => $" - {t.FullName}"));
            LogVerbose($"[DumpClassesInternal] Queries Types: \n" + list);
            Dictionary<string, List<RemoteTypeBase>> allTypesToDump = RecursiveTypesSearch(queriedTypes);
            string extendedList = string.Join("\n", allTypesToDump.Select(kvp => $" - {kvp.Key}: {string.Join(", ", kvp.Value.Select(t => t.FullName))}"));
            LogVerbose($"[DumpClassesInternal] Types plus Dependencies: \n" + extendedList);

            // Create the HashSet of all dumped type full names ONCE for efficiency
            var allDumpedTypeFullNames = allTypesToDump.Values
                .SelectMany(typeList => typeList)
                .Select(t => t.FullName.Split('!').Last())
                .Where(name => name != null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Process each candidate group (by key)
            foreach (KeyValuePair<string, List<RemoteTypeBase>> kvp in allTypesToDump)
            {
                LogVerbose($"[DumpClassesInternal] Dumping for filter {kvp.Key}");

                (string typeFullName, string fileName) = DumpType(app, tempDir, kvp.Value, allDumpedTypeFullNames); // Pass all types for this key and pre-computed HashSet

                if (typeFullName != null && fileName != null)
                {
                    Console.WriteLine($"{typeFullName}|{fileName}");
                }
                else
                {
                    LogVerbose($"[DumpClassesInternal] Dumping FAILED for key: {kvp.Key} ({string.Join(", ", kvp.Value.Select(t => t.FullName))})");
                }
            }

            return 0; // Return 0 for success
        }

        // Accepts all types for a key, selects the one with the most members, and adds a comment listing all type full names
        private (string typeFullName, string fileName) DumpType(RemoteApp app, string tempDir, List<RemoteTypeBase> types, HashSet<string> allDumpedTypeFullNames)
        {
            if (types == null || types.Count == 0)
                return (null, null);

            // Select the type with the most members
            RemoteTypeBase selectedType = types
                .OrderByDescending(t => (t.GetMembers()?.Length) ?? 0)
                .First();

            // Compose a normalized filename from the key (namespace+class)
            string typeFullName = selectedType.FullName;
            Path.GetInvalidFileNameChars()
                .ToList()
                .ForEach(c => typeFullName = typeFullName.Replace(c, '_'));
            string fileName = Path.Combine(tempDir, $"{typeFullName}.cs");

            // Only write if file doesn't exist or is empty
            if (!File.Exists(fileName) || new FileInfo(fileName).Length == 0)
            {
                StringBuilder codeBuilder = new StringBuilder();
                
                // Store overlapping type full names for the current type
                var overlappingTypeFullNames = types.Select(t => t.FullName).ToList();
                
                bool worthy = WriteClassCodeWithTypeNames(selectedType, codeBuilder, overlappingTypeFullNames, allDumpedTypeFullNames);
                if (!worthy)
                    return (null, null);
                File.WriteAllText(fileName, codeBuilder.ToString());
            }
            return (typeFullName, fileName);
        }

        private bool WriteClassCodeWithTypeNames(Type remoteType, StringBuilder writer, List<string> overlappingTypeFullNames, HashSet<string> allDumpedTypeFullNames)
        {
            try
            {
                // Get the remote type
                if (remoteType == null)
                {
                    LogVerbose($"Null Type as input?");
                    return false;
                }

                string? dllName = remoteType.Assembly.GetName().Name;
                string? fullName = remoteType.FullName;
                string className = remoteType.Name;

                // Namespace
                string? namespaceName = remoteType.Namespace;
                bool hasNamespace = !string.IsNullOrEmpty(namespaceName);

                // Create the model for the template
                var model = new ClassModel
                {
                    OverlappingTypeFullNames = overlappingTypeFullNames,
                    ClassName = className,
                    NamespaceName = namespaceName,
                    HasNamespace = hasNamespace,
                    FullName = fullName ?? string.Empty,
                    DllName = dllName ?? string.Empty
                };

                // Handle namespace parts for nested classes
                if (hasNamespace)
                {
                    string[] nsParts = namespaceName.Split(new[] { "::" }, StringSplitOptions.None);
                    model.NamespaceParts = nsParts;
                    
                    // Check which namespace parts are actually classes
                    var parentClassFlags = new bool[nsParts.Length];
                    var indentStrings = new string[nsParts.Length];
                    
                    for (int i = 0; i < nsParts.Length; i++)
                    {
                        // Build the partial type name up to this point
                        string partialTypeName = string.Join("::", nsParts.Take(i + 1));
                        
                        // Check if this partial name exists as a class in ALL the types we're dumping
                        parentClassFlags[i] = allDumpedTypeFullNames.Contains(partialTypeName);
                        
                        // Pre-calculate indentation strings
                        indentStrings[i] = new string(' ', i * 4);
                    }
                    
                    model.ParentClassFlags = parentClassFlags;
                    model.IndentStrings = indentStrings;
                    
                    // Calculate indent based on nesting level
                    if (nsParts.Length == 1)
                    {
                        model.Indent = "    "; // Just namespace
                    }
                    else
                    {
                        model.Indent = new string(' ', (nsParts.Length) * 4); // Namespace + nested classes
                    }
                }
                else
                {
                    model.Indent = "";
                    model.ParentClassFlags = Array.Empty<bool>();
                    model.IndentStrings = Array.Empty<string>();
                }

                // Generate members
                if (!TryDumpMembersToModel(remoteType, className, model))
                    return false;

                // Render the template
                var template = _classWrapperTemplate.Value;
                var scriptObject = new ScriptObject();
                scriptObject.Import(model, renamer: member => ConvertToSnakeCase(member.Name));
                
                var context = new TemplateContext();
                context.PushGlobal(scriptObject);
                
                var result = template.Render(context);
                writer.Append(result);

                return true;
            }
            catch (Exception ex)
            {
                LogVerbose($"Error writing class code for {remoteType.FullName}: {ex.Message}");
                return false;
            }
        }

        private Dictionary<string, List<RemoteTypeBase>> RecursiveTypesSearch(List<RemoteTypeBase> queriedTypes)
        {
            // This queue will hold all types that we still need to process, queried or not
            // By NAMESPACE + CLASS NAME
            Queue<RemoteTypeBase> typesToProcess = new(queriedTypes);
            // Keep track of all types ever enqueued, by FULL TYPE NAMES
            HashSet<string> enqueuedTypes = queriedTypes
                .Select(t => t.FullName!)
                .ToHashSet();

            // This dict will hold all types that we need to dump
            // Key: <namespace + class name>, Value: List of RemoteTypeBase objects that match this key
            Dictionary<string, List<RemoteTypeBase>> nsClassToTypes = new();

            // Helper to get the key: <namespace + class name>
            static string GetNamespaceClassKey(RemoteTypeBase type)
            {
                string ns = type.Namespace ?? "";
                string name = type.Name ?? "";
                return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
            }

            while (typesToProcess.Count > 0)
            {
                RemoteTypeBase currentType = typesToProcess.Dequeue();
                if (currentType == null)
                    continue;

                // Ensure the output list of types exists for this <namespace> + <class name> pair
                string key = GetNamespaceClassKey(currentType);
                if (!nsClassToTypes.TryGetValue(key, out var typeList))
                {
                    typeList = new List<RemoteTypeBase>();
                    nsClassToTypes[key] = typeList;
                }

                typeList.Add(currentType);

                // Get all members of the current type
                MemberInfo[] members = currentType.GetMembers();
                LogVerbose($"[RecursiveTypesSearch] Processing class: {currentType.FullName}");
                foreach (MemberInfo member in members)
                {
                    LogVerbose($"[RecursiveTypesSearch] Processing member: {member.Name} of class: {currentType.FullName}");
                    string debug___member_ToString = member.ToString();
                    // If this is a method, check its return type and parameters
                    if (member is MethodInfo method)
                    {
                        Type actualRetType = method.ReturnType;
                        while (actualRetType is PointerType pType)
                        {
                            actualRetType = pType.Inner;
                        }

                        // Check return type
                        if (actualRetType is RemoteTypeBase returnType)
                        {
                            Enqueue(returnType);
                        }

                        if (member is IRttiMethodBase rttiMethod)
                        {
                            LogVerbose($"[RecursiveTypesSearch] Processing IRttiMethodBase: {rttiMethod.Name} of class: {currentType.FullName}");
                            // Print UndecoratedSignature
                            string reconstructedSignature = rttiMethod.UndecoratedSignature;
                            if (reconstructedSignature != null)
                            {
                                LogVerbose($"[RecursiveTypesSearch] UndecoratedSignature: {reconstructedSignature}");
                            }
                            // Print reconstructed signature by COMBINING the TYPE objects from return type and parameters
                            var paramTypeNames = rttiMethod.LazyParamInfos
                                .Select(p =>
                                {
                                    Type paramType = p.TypeResolver.Value;
                                    while (paramType is PointerType pt)
                                    {
                                        paramType = pt.Inner;
                                    }
                                    return paramType.FullName ?? "unknown";
                                })
                                .ToArray();
                            string reconstructedSignatureFromTypes = $"{rttiMethod.LazyRetType.Value.FullName} {rttiMethod.Name}({string.Join(", ", paramTypeNames)})";
                            if (reconstructedSignatureFromTypes != null)
                            {
                                LogVerbose($"[RecursiveTypesSearch] Reconstructed Signature from Types: {reconstructedSignatureFromTypes}");
                            }


                            // Check parameters
                            foreach (LazyRemoteParameterResolver param in rttiMethod.LazyParamInfos)
                            {
                                Type actualParamType = param.TypeResolver.Value;
                                while (actualParamType is PointerType pType)
                                {
                                    actualParamType = pType.Inner;
                                }

                                if (actualParamType is RemoteTypeBase paramType)
                                {
                                    Enqueue(paramType);
                                }
                            }
                        }
                        else
                        {
                            throw new Exception("WTF NOT AN IRttiMethodBase? " + member.GetType().FullName);
                        }
                    }
                    else if (member is PropertyInfo property)
                    {
                        // Check property type
                        if (property.PropertyType is RemoteTypeBase propertyType)
                        {
                            Enqueue(propertyType);
                        }
                    }
                    else if (member is FieldInfo field)
                    {
                        // Check field type
                        if (field.FieldType is RemoteTypeBase fieldType)
                        {
                            Enqueue(fieldType);
                        }
                    }
                }
            }

            return nsClassToTypes;


            //Local method for Enqueuing types, avoiding ALREADY processed types
            void Enqueue(RemoteTypeBase type)
            {
                if (type == null || enqueuedTypes.Contains(type.FullName))
                    return;
                LogVerbose($"Enqueuing type: {type.FullName}");
                typesToProcess.Enqueue(type);
                enqueuedTypes.Add(type.FullName);
            }
        }

        private List<RemoteTypeBase> GetTypesToDump(string[] filters, RemoteApp app)
        {
            var allCandidates = new List<CandidateType>();
            foreach (string filter in filters)
            {
                LogVerbose($"Querying types with filter: {filter}");
                var candidateTypes = app.QueryTypes(filter).ToList();
                LogVerbose($"Found {candidateTypes.Count} types for filter: {filter}");
                allCandidates.AddRange(candidateTypes);
            }

            List<RemoteTypeBase> remoteTypes = new List<RemoteTypeBase>();
            foreach (var candidate in allCandidates)
            {
                LogVerbose($"Upgrading candidate to remote type for: {candidate.TypeFullName}");
                RemoteTypeBase? remoteType = app.GetRemoteType(candidate) as RemoteTypeBase;
                if (remoteType == null)
                {
                    LogVerbose($"Failed to resolve remote type for: {candidate.TypeFullName}");
                    continue;
                }
                remoteTypes.Add(remoteType);
            }

            return remoteTypes;
        }

        private void WriteHelperClass(StringBuilder writer)
        {
            var template = _baseHelperTemplate.Value;
            var result = template.Render();
            writer.Append(result);
        }

        private void WriteGlobalAppHelperClass(StringBuilder writer)
        {
            var template = _globalAppHelperTemplate.Value;
            var result = template.Render();
            writer.Append(result);
        }

        private void WriteMangledNameAttribute(StringBuilder writer)
        {
            var template = _mangledNameAttributeTemplate.Value;
            var result = template.Render();
            writer.Append(result);
        }

        private void WriteOriginalFullTypeNameAttribute(StringBuilder writer)
        {
            var template = _originalFullTypeNameAttributeTemplate.Value;
            var result = template.Render();
            writer.Append(result);
        }

        private static string GetEmbeddedTemplate(string templateName)
        {
            var templatePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Templates", templateName);
            if (File.Exists(templatePath))
            {
                return File.ReadAllText(templatePath);
            }
            
            // Fallback to embedded resources if needed
            var assembly = typeof(ClassDumper).Assembly;
            var resourceName = $"rnet_class_dump.Templates.{templateName}";
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            
            throw new FileNotFoundException($"Template {templateName} not found");
        }

        private bool TryDumpMembersToModel(Type remoteType, string className, ClassModel model)
        {
            MemberInfo[] members = remoteType.GetMembers();
            if (members.Length == 0)
                return true;

            string cppMainFullTypeName = remoteType.FullName!;
            Dictionary<string, string> memberTypes = new Dictionary<string, string>(); // Tracks member names and their types
            Dictionary<string, LazyRemoteTypeResolver> subClassesDict = new Dictionary<string, LazyRemoteTypeResolver>();
            
            foreach (MemberInfo member in members)
            {
                // Collected implied dependency types
                GetDependencyTypes(member, out Dictionary<string, LazyRemoteTypeResolver> otherTypesUsedTemp);
                foreach (var kvp in otherTypesUsedTemp)
                {
                    string csharpFullTypeName = kvp.Key;
                    if (subClassesDict.ContainsKey(csharpFullTypeName))
                        continue;

                    subClassesDict[csharpFullTypeName] = kvp.Value;

                    // Try to check for subclasses by comparing "Full Type Names"
                    string cppFullTypeName = kvp.Value.TypeFullName.TrimEnd('*');
                    if (!cppFullTypeName.StartsWith(cppMainFullTypeName) || cppFullTypeName.Length <= cppMainFullTypeName.Length)
                        continue;

                    // Cut just the name: everything after last dot
                    int lastDotIndex = csharpFullTypeName.LastIndexOf('.');
                    if (lastDotIndex == -1)
                        continue;

                    string typeName = csharpFullTypeName.Substring(lastDotIndex + 1);
                    memberTypes[typeName] = "SubClass";
                }
            }

            HashSet<string> forbiddenMembers = new HashSet<string>();
            foreach (MemberInfo member in members)
            {
                string memberName = member.Name;

                // Check for conflicts between methods and subclasses
                if (memberTypes.ContainsKey(memberName))
                {
                    if (memberTypes[memberName] != member.MemberType.ToString())
                    {
                        // Conflict detected! We don't want to write those members.
                        forbiddenMembers.Add(memberName);
                        continue;
                    }
                }

                // Track the member type
                memberTypes[memberName] = member.MemberType.ToString();
            }

            var declaredMethods = new Dictionary<string, HashSet<string>>();
            foreach (MemberInfo member in members)
            {
                List<string> memberLines = WriteMember(className, member);
                string combined = string.Join("\n\t\t", memberLines);
                var memberModel = new MemberModel { Content = [combined] };

                // Check for various warning conditions
                string prefix = string.Empty;
                List<string> warnings = new List<string>();

                if (IsOverlappingMethod(declaredMethods, member))
                {
                    warnings.Add("This method's reduced signature overlaps with another one.");
                }

                string memberName = member.Name;
                if (forbiddenMembers.Contains(memberName))
                {
                    warnings.Add($"{memberName} member is conflicting with another member or subclass.");
                }

                // Check for C++ operator overloading methods
                if (IsCppOperatorMethod(memberName))
                {
                    warnings.Add($"C++ operator overloading method '{memberName}' is not supported.");
                }

                // Check for C++ internal methods with invalid C# identifier characters (e.g., backtick)
                if (IsCppInternalMethod(memberName))
                {
                    warnings.Add($"C++ internal method '{memberName}' is not supported.");
                }

                if (warnings.Any())
                {
                    List<string> newContent = new List<string>(memberLines.Count + 1);
                    string warning = string.Join(" ", warnings.Select(w => $"// WARNING: {w}"));
                    newContent.Add(warning);
                    newContent.AddRange(memberLines.Select(line => {
                        var trimmed = line.TrimStart();
                        return trimmed.StartsWith("//") ? trimmed : "// " + trimmed;
                    }));

                    // Properly comment out the entire content with consistent indentation
                    memberModel.Content = newContent.ToArray();
                }

                model.Members.Add(memberModel);
            }

            return true;
        }

        /// <summary>
        /// Determines if a method name is a C++ internal method with invalid C# identifier characters
        /// (e.g., names containing backticks like `default constructor closure')
        /// </summary>
        private bool IsCppInternalMethod(string methodName)
        {
            return !string.IsNullOrEmpty(methodName) && methodName.Contains('`');
        }

        /// <summary>
        /// Determines if a method name represents a C++ operator overloading method
        /// </summary>
        /// <param name="methodName">The method name to check</param>
        /// <returns>True if the method is a C++ operator overloading method</returns>
        private bool IsCppOperatorMethod(string methodName)
        {
            if (string.IsNullOrEmpty(methodName))
                return false;

            // Check if method name starts with "operator"
            if (!methodName.StartsWith("operator", StringComparison.Ordinal))
                return false;

            // If it's exactly "operator[]", we already handle this case elsewhere
            if (methodName == "operator[]")
                return false;

            // Check for any special characters commonly used in operators
            // This includes arithmetic, comparison, assignment, and other operators
            string operatorPart = methodName.Substring(8); // Remove "operator" prefix

            // Check if the remaining part contains any special characters
            foreach (char c in operatorPart)
            {
                if (!char.IsLetterOrDigit(c) && c != '_')
                {
                    return true; // Contains special characters, likely an operator
                }
            }

            return false;
        }

        private bool IsOverlappingMethod(Dictionary<string, HashSet<string>> addedMethodsCache, MemberInfo member)
        {
            if (member is not MethodInfo method)
                return false;

            // If this is a method, compose list of *actual* parameters types that we're going to use
            // since some are "downgraded" to dynamic
            ParameterInfo[] parametersInfo = method.GetParameters();
            string restarizedParameters = string.Empty;
            for (int i = 0; i < parametersInfo.Length; i++)
            {
                ParameterInfo param = parametersInfo[i];
                (string _, string csharpExpression) = GetTypeIdentifier(param, out bool isObject);
                if (restarizedParameters.Length > 0)
                    restarizedParameters += ", ";
                restarizedParameters += csharpExpression;
            }
            HashSet<string>? existingSignaturesForCurrentMethod;
            if (!addedMethodsCache.TryGetValue(method.Name, out existingSignaturesForCurrentMethod))
            {
                existingSignaturesForCurrentMethod = new HashSet<string>();
                addedMethodsCache[method.Name] = existingSignaturesForCurrentMethod;
            }
            return !existingSignaturesForCurrentMethod.Add(restarizedParameters);
        }

        private void GetDependencyTypes(MemberInfo member, out Dictionary<string, LazyRemoteTypeResolver> otherTypesUsed)
        {
            otherTypesUsed = new Dictionary<string, LazyRemoteTypeResolver>();
            if (member is RemoteRttiMethodInfo rttiMethod)
            {
                // Parameters list
                foreach (var param in rttiMethod.LazyParamInfos)
                {
                    var paramType = param.TypeResolver.Value;
                    (string _, string csharpExpression) = GetTypeIdentifier(param, out bool isObject);
                    if (isObject)
                        otherTypesUsed[csharpExpression] = param.TypeResolver;
                }

                // Ret Value
                var returnType = rttiMethod.LazyRetType.Value;
                (string _, string csharpExpressionRetType) = GetTypeIdentifier(rttiMethod.LazyRetType, out bool isObjectRetType);
                if (isObjectRetType)
                    otherTypesUsed[csharpExpressionRetType] = rttiMethod.LazyRetType;
            }
        }

        private List<string> WriteMember(string className, MemberInfo member)
        {
            var lines = new List<string>();
            
            if (member is PropertyInfo property)
            {
                lines.Add($"public dynamic {property.Name} {{ get => __dro.{property.Name}; set => __dro.{property.Name} = value; }}");
            }
            else if (member is FieldInfo field)
            {
                if (field.Name == "vftable")
                {
                    lines.Add($"// Unsupported vftable FIELD: {member.MemberType}. Name: {member.Name}");
                    return lines;
                }
                lines.Add($"public dynamic {field.Name} {{ get => __dro.{field.Name}; set => __dro.{field.Name} = value; }}");
            }
            else if (member is IRttiMethodBase rttiMethod)
            {
                bool isConstructor = rttiMethod.Name == className;
                bool isStatic = rttiMethod is RemoteRttiMethodInfo mi && mi.IsStatic;

                // Arguments list
                int argsSkip = 1; // Skipping 'this' for instance methods
                if (isStatic)
                    argsSkip = 0;
                IEnumerable<LazyRemoteParameterResolver> paramInfos = rttiMethod.LazyParamInfos.Skip(argsSkip);
                List<RenderedParameter> parameters = ConstructParametersList(paramInfos);
                string invocationArgs = ConstructArgumentsList(paramInfos);

                // Return Type
                (string declaredRetType, string csharpExpressionRetType) = GetTypeIdentifier(rttiMethod.LazyRetType, out bool isObjectRet);
                string formattedRetType = FormatTypeIdentifier(declaredRetType, csharpExpressionRetType) + " ";
                if (isConstructor)
                    formattedRetType = string.Empty; // Constructors don't have return type

                string body;
                if (isStatic)
                {
                    string argTypes = string.Join(", ", paramInfos.Select(p =>
                    {
                        (string declared, string csharpExpression) = GetTypeIdentifier(p, out bool isObj);
                        if (csharpExpression == "dynamic")
                            csharpExpression = $"typeof(WildCardType) /* {declared} */";
                        else if (isObj)
                            csharpExpression = csharpExpression + ".RemoteType";
                        else
                            csharpExpression = $"typeof({csharpExpression})";
                        return csharpExpression;
                    }));

                    body = $"__invokeStatic(RemoteType, \"{rttiMethod.Name}\", new Type[] {{{argTypes}}}, new object[] {{{invocationArgs}}})";
                }
                else
                {
                    body = $"__dro.{rttiMethod.Name}({invocationArgs})";
                }

                if (IsPrimitive(csharpExpressionRetType))
                {
                    // For primitives, add a lousy cast.
                    string castToUlong = $"(ulong)(UIntPtr)({body})";
                    if (csharpExpressionRetType == "bool")
                    {
                        body = $"({castToUlong}) != 0";
                    }
                    else if (csharpExpressionRetType == "void")
                    {
                        // Do nothing. Not return type - no need to cast to anything else.
                    }
                    else
                    {
                        body = $"({csharpExpressionRetType}){castToUlong}";
                    }
                }
                else if (isObjectRet)
                {
                    if (csharpExpressionRetType == "dynamic")
                    {
                        // If the return type is dynamic, we can just return the body as is
                    }
                    else
                    {
                        // For objects, we need to wrap it in a DynamicRemoteObject
                        body = $"new {csharpExpressionRetType}((DynamicRemoteObject){body})";
                    }
                }

                string staticModifier = isStatic ? "static " : string.Empty;
                string virtualModifier = !isStatic ? "virtual " : string.Empty;
                string managedNameAttribute = string.IsNullOrEmpty(rttiMethod.MangledName) ?
                    "// WARNING: Mangled name is empty?" :
                    $"[MangledName(\"{rttiMethod.MangledName}\")] ";
                string bodyExpression = $"\t\t\t\t\t=> {body};";
                string methodSignature = $"public {staticModifier}{virtualModifier}{formattedRetType}{rttiMethod.Name}";

                bool commentOutSignature = false;
                if (isConstructor)
                {
                    // It's a constructor
                    lines.Add("// Constructor (Not supported)");
                    commentOutSignature = true;
                }
                else if (rttiMethod.Name.StartsWith("~"))
                {
                    // It's a destructor
                    lines.Add("// Destructor (Not supported)");
                    commentOutSignature = true;
                }
                // Catch C++ internal methods with invalid C# identifier characters (e.g., backtick).
                // e.g., `default constructor closure', `scalar deleting destructor', etc.
                else if (rttiMethod.Name.Contains('`'))
                {
                    lines.Add("// CppInternalMethod (Not supported)");
                    commentOutSignature = true;
                }
                // Catch C++ operator overloading methods.
                // e.g., operator+, operator-, operator==, operator!=, operator[], etc.
                else if (rttiMethod.Name.StartsWith("operator") &&
                         rttiMethod.Name.Length > 8 &&
                         !char.IsLetterOrDigit(rttiMethod.Name[8]) && rttiMethod.Name[8] != '_')
                {
                    lines.Add("// Operator (Not supported)");
                    commentOutSignature = true;
                }

                string commentPrefix = commentOutSignature ? "// " : "";
                lines.Add(commentPrefix + managedNameAttribute);
                if (parameters.Count == 0)
                {
                    // Signature without args
                    lines.Add(commentPrefix + methodSignature + "()");
                }
                else
                {
                    // Signature with args
                    lines.Add(commentPrefix + methodSignature + "(");
                    for (int i = 0; i < parameters.Count; i++)
                    {
                        RenderedParameter param = parameters[i];
                        // Mangled Name attribute
                        lines.Add(commentPrefix + "\t\t\t" + param.Attribute);
                        // Parameter declaration
                        // e.g., ulong a3
                        string declarationLine = "\t\t\t" + param.Declaration;
                        if (i < parameters.Count - 1)
                            declarationLine += ",";
                        else
                            declarationLine += ")";
                        lines.Add(commentPrefix + declarationLine);
                    }
                }
                lines.Add(commentPrefix + bodyExpression);
            }
            else if (member is MethodInfo method)
            {
                // Assuming no parameters for simplicity
                string parameters = string.Join(", ", method.GetParameters().Select(p => $"dynamic /*{p.ParameterType.Name}*/ {p.Name}"));
                lines.Add($"public dynamic /*{method.ReturnType.Name}*/ {method.Name}({parameters}) => __dro.{method.Name}({string.Join(", ", method.GetParameters().Select(p => GetTypeIdentifier(p, out _)))});");
            }
            else
            {
                lines.Add($"// Unsupported member type: {member.MemberType}. Name: {member.Name}");
            }
            
            return lines;
        }

        class RenderedParameter
        {
            public string Attribute { get; set; }
            public string Declaration { get; set; }
        }

        private List<RenderedParameter> ConstructParametersList(IEnumerable<LazyRemoteParameterResolver> paramInfos)
        {
            List<RenderedParameter> final = new();
            foreach (LazyRemoteParameterResolver paramInfo in paramInfos)
            {
                (string declaredTypeName, string csharpTypeExpression) = GetTypeIdentifier(paramInfo, out bool _);
                RenderedParameter renderedParameter = new RenderedParameter
                {
                    Attribute = $"[OriginalFullTypeName(\"{declaredTypeName}\")]",
                    Declaration = $"{csharpTypeExpression} {paramInfo.Name}"
                };
                final.Add(renderedParameter);
            }
            return final;
        }

        private string ConstructArgumentsList(IEnumerable<LazyRemoteParameterResolver> paramInfos)
        {
            string invocationArgs = string.Empty;
            foreach (LazyRemoteParameterResolver param in paramInfos)
            {
                if (invocationArgs.Length > 0)
                    invocationArgs += ", ";

                GetTypeIdentifier(param, out bool isObject);
                invocationArgs += param.Name;
                if (isObject)
                    invocationArgs += ".__dro";
            }

            return invocationArgs;
        }

        private (string declared, string csharpExpression) GetTypeIdentifier(LazyRemoteParameterResolver resolver, out bool isObject) => GetTypeIdentifier(resolver.TypeResolver, out isObject);
        private (string declared, string csharpExpression) GetTypeIdentifier(LazyRemoteTypeResolver resolver, out bool isObject)
        {
            string input = resolver.TypeFullName;
            // 'bool' doesn't have full type name...
            if (input == null)
                input = resolver.TypeName;
            // If we DO get a full type name, we need to remove the assembly name
            if (input.Contains("!"))
                input = input.Split('!')[1];

            var rawResults = GetTypeIdentifier(input, out isObject);

            // HACK: If RemoteNET failed to dump the type to a "RemoteBaseType",
            // we resort to dynamic
            if (isObject)
            {
                Type actual = resolver.Value;
                while (actual is PointerType pType)
                {
                    actual = pType.Inner;
                }

                if (actual is DummyRttiType)
                {
                    return (input, "dynamic");
                }
            }
            return rawResults;
        }

        private (string declared, string csharpExpression) GetTypeIdentifier(ParameterInfo parameterInfo, out bool isObject)
        {
            string? fullName = parameterInfo.ParameterType.FullName;
            if (fullName == null)
                throw new ArgumentNullException("parameterInfo.ParameterType.FullName");
            return GetTypeIdentifier(fullName, out isObject);
        }

        private (string declared, string csharpExpression) GetTypeIdentifier(string str, out bool isObject)
        {
            string csharpExpression;
            bool isPointer = str.EndsWith("*");
            bool isPrimitive = IsPrimitive(str);
            bool isEnum = str.StartsWith("enum ");
            bool isMultiLevelPointer = str.EndsWith("**");
            bool isFunction = str.Contains("(") && str.Contains(")");

            isObject = !isPrimitive && !isEnum && !isFunction;

            if ((isPrimitive && isPointer) || isEnum)
            {
                csharpExpression = $"ulong"; // TODO: ulong is not the best choice... IntPtr didn't work. Maybe nuint?
            }
            else if (str.Contains("<") || isMultiLevelPointer)
                csharpExpression = $"dynamic";
            else if (str == "int64_t")
                csharpExpression = "long";
            else if (str == "uint64_t")
                csharpExpression = "ulong";
            else if (str == "int32_t")
                csharpExpression = "int";
            else if (str == "uint32_t")
                csharpExpression = "uint";
            else if (str == "int16_t")
                csharpExpression = "short";
            else if (str == "uint16_t")
                csharpExpression = "ushort";
            else if (str == "System.Void")
                csharpExpression = "void";
            else if (str == "System.Boolean")
                csharpExpression = "bool";
            else if (str == "System.Byte")
                csharpExpression = "byte";
            else if (str == "System.SByte")
                csharpExpression = "sbyte";
            else if (str == "System.Int8")
                csharpExpression = "sbyte";
            else if (str == "System.UInt8")
                csharpExpression = "byte";
            else if (str == "System.Int16")
                csharpExpression = "short";
            else if (str == "System.UInt16")
                csharpExpression = "ushort";
            else if (str == "System.Int32")
                csharpExpression = "int";
            else if (str == "System.UInt32")
                csharpExpression = "uint";
            else if (str == "System.Int64")
                csharpExpression = "long";
            else if (str == "System.UInt64")
                csharpExpression = "ulong";
            else if (str == "System.Single")
                csharpExpression = "float";
            else if (str == "System.Double")
                csharpExpression = "double";
            else if (str == "System.String")
                csharpExpression = "string";
            else if (str == "System.Char")
                csharpExpression = "char";
            else
            {
                // TODO: Used to check "IsPointer" here but something went wrong and the cases combined...
                csharpExpression = str.Replace("::", ".").TrimEnd('*', '&');
            }

            return (str, csharpExpression);
        }

        private bool IsPrimitive(string str)
        {
            str = str.TrimEnd('*');
            return str == "int" ||
                str == "uint" ||
                str == "long" ||
                str == "ulong" ||
                str == "short" ||
                str == "ushort" ||
                str == "char" ||
                str == "byte" ||
                str == "sbyte" ||
                str == "bool" ||
                str == "float" ||
                str == "double" ||
                str == "void" ||

                str == "System.Char" ||
                str == "System.Byte" ||
                str == "System.SByte" ||
                str == "System.Boolean" ||
                str == "System.Int8" ||
                str == "System.UInt8" ||
                str == "System.Int16" ||
                str == "System.UInt16" ||
                str == "System.Int32" ||
                str == "System.UInt32" ||
                str == "System.Int64" ||
                str == "System.UInt64" ||
                str == "System.Single" ||
                str == "System.Double" ||
                str == "System.Void" ||

                str == "int8_t" ||
                str == "uint8_t" ||
                str == "int16_t" ||
                str == "uint16_t" ||
                str == "int32_t" ||
                str == "uint32_t" ||
                str == "int64_t" ||
                str == "uint64_t";
        }

        /// <summary>
        /// Converts CamelCase strings to snake_case for Scriban template variables
        /// </summary>
        /// <param name="input">CamelCase string</param>
        /// <returns>snake_case string</returns>
        private static string ConvertToSnakeCase(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            var result = new StringBuilder();
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (char.IsUpper(c) && i > 0)
                {
                    result.Append('_');
                }
                result.Append(char.ToLowerInvariant(c));
            }
            return result.ToString();
        }

        string FormatTypeIdentifier(string declaredType, string csharpExpression)
        {
            var res = $"{csharpExpression}";
            if (declaredType != csharpExpression)
                res += $" /* {declaredType} */";
            return res;
        }
    }
}
