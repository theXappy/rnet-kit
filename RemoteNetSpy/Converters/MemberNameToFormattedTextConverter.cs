using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace RemoteNetSpy.Converters
{
    /// <summary>
    /// Multi-value converter that colorizes method signatures with Visual Studio-like syntax highlighting.
    /// Used in both ObjectViewerControl (for member grid) and TypeView (for members list).
    /// 
    /// Takes three inputs:
    /// 1. Member name/signature (string)
    /// 2. Member type (string) - "Method", "Field", "Property", etc.
    /// 3. Use trailing return type syntax (bool) - optional, default false
    /// 
    /// Returns a TextBlock with colored syntax for methods, fields, and properties:
        /// - Primitive types: Blue
        /// - Class types: Green
    /// - Method names: Bright Yellow  
    /// - Parameter names: Gray
    /// - Non-members: Default light gray
    /// </summary>
    public class MemberNameToFormattedTextConverter : IMultiValueConverter
    {
        // Visual Studio C# colors (approximation for dark theme)
        private static readonly SolidColorBrush PrimitiveTypeBrush = new SolidColorBrush(Color.FromRgb(86, 156, 214)); // Blue
        private static readonly SolidColorBrush ClassTypeBrush = new SolidColorBrush(Color.FromRgb(78, 201, 176)); // Green
        private static readonly SolidColorBrush MethodNameBrush = new SolidColorBrush(Color.FromRgb(220, 220, 170)); // Bright Yellow
        private static readonly SolidColorBrush ParameterNameBrush = new SolidColorBrush(Color.FromRgb(156, 156, 156)); // Gray
        private static readonly SolidColorBrush DefaultBrush = new SolidColorBrush(Color.FromRgb(220, 220, 220)); // Light Gray
        private static readonly SolidColorBrush ArrowBrush = new SolidColorBrush(Color.FromRgb(156, 156, 156)); // Gray for the -> arrow
        private static readonly HashSet<string> PrimitiveTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint",
            "long", "ulong", "short", "ushort", "string", "object", "dynamic", "void",
            "nint", "nuint"
        };

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 2 || values[0] is not string name || values[1] is not string memberType)
            {
                return new TextBlock { Text = values[0]?.ToString() ?? "", Foreground = DefaultBrush };
            }

            // Determine if trailing return type syntax is requested (3rd binding value)
            bool useTrailingReturnType = values.Length >= 3 && values[2] is bool trailing && trailing;

            if (memberType == "Method")
            {
                // Check if this is a full signature or just a method name
                if (name.Contains("(") && name.Contains(")"))
                {
                    // Full signature - colorize it
                    return CreateColorizedMethod(name, useTrailingReturnType);
                }

                // Just a method name - highlight it in yellow
                return new TextBlock { Text = name, Foreground = MethodNameBrush };
            }

            if (memberType == "Field" || memberType == "Property")
            {
                return CreateColoredFieldProp(name);
            }

            return new TextBlock { Text = name, Foreground = DefaultBrush };
        }

        private TextBlock CreateColorizedMethod(string signature, bool useTrailingReturnType)
        {
            var textBlock = new TextBlock();
            
            // Pattern to match method signatures:
            // returnType methodName(paramType1 paramName1, paramType2 paramName2, ...)
            var methodPattern = @"^(.+?)\s+([a-zA-Z_][a-zA-Z0-9_<>]*)\s*\((.*)\)\s*$";
            var match = Regex.Match(signature, methodPattern);

            if (!match.Success)
            {
                // Try a more flexible pattern for complex signatures
                return CreateFallbackColorizedTextBlock(signature, useTrailingReturnType);
            }

            var returnType = match.Groups[1].Value.Trim();
            var methodName = match.Groups[2].Value;
            var parameters = match.Groups[3].Value.Trim();

            if (useTrailingReturnType)
            {
                // Trailing return type syntax: method_name(params...) -> return_type
                // Add method name (bright yellow)
                textBlock.Inlines.Add(new Run(methodName) { Foreground = MethodNameBrush });

                // Add opening parenthesis
                textBlock.Inlines.Add(new Run("(") { Foreground = DefaultBrush });

                // Parse and colorize parameters
                if (!string.IsNullOrEmpty(parameters))
                {
                    ColorizeParameters(textBlock, parameters);
                }

                // Add closing parenthesis
                textBlock.Inlines.Add(new Run(")") { Foreground = DefaultBrush });

                // Add arrow
                textBlock.Inlines.Add(new Run(" -> ") { Foreground = ArrowBrush });

                // Add return type
                AppendColoredType(textBlock, returnType);
            }
            else
            {
                // Traditional syntax: return_type method_name(params...)
                // Add return type
                AppendColoredType(textBlock, returnType);
                textBlock.Inlines.Add(new Run(" "));

                // Add method name (bright yellow)
                textBlock.Inlines.Add(new Run(methodName) { Foreground = MethodNameBrush });

                // Add opening parenthesis
                textBlock.Inlines.Add(new Run("(") { Foreground = DefaultBrush });

                // Parse and colorize parameters
                if (!string.IsNullOrEmpty(parameters))
                {
                    ColorizeParameters(textBlock, parameters);
                }

                // Add closing parenthesis
                textBlock.Inlines.Add(new Run(")") { Foreground = DefaultBrush });
            }

            return textBlock;
        }

        private TextBlock CreateFallbackColorizedTextBlock(string signature, bool useTrailingReturnType)
        {
            var textBlock = new TextBlock();
            
            // Look for method patterns with parentheses
            if (signature.Contains("(") && signature.Contains(")"))
            {
                // Find the last occurrence of opening parenthesis to handle complex return types
                int parenIndex = signature.LastIndexOf('(');
                if (parenIndex > 0)
                {
                    var beforeParen = signature.Substring(0, parenIndex).Trim();
                    var afterParen = signature.Substring(parenIndex);
                    
                    // Try to split return type and method name
                    // Look for the last space before the parentheses, but be careful with generic types
                    int lastSpaceIndex = FindLastSpaceOutsideGenerics(beforeParen);
                    if (lastSpaceIndex > 0)
                    {
                        var returnType = beforeParen.Substring(0, lastSpaceIndex).Trim();
                        var methodName = beforeParen.Substring(lastSpaceIndex + 1).Trim();
                        
                        if (useTrailingReturnType)
                        {
                            // Trailing return type syntax
                            // Color method name
                            textBlock.Inlines.Add(new Run(methodName) { Foreground = MethodNameBrush });
                            
                            // Color parameters
                            ColorizeParametersPart(textBlock, afterParen);
                            
                            // Add arrow
                            textBlock.Inlines.Add(new Run(" -> ") { Foreground = ArrowBrush });
                            
                            // Color return type
                            AppendColoredType(textBlock, returnType);
                        }
                        else
                        {
                            // Traditional syntax
                            // Color return type
                            AppendColoredType(textBlock, returnType);
                            textBlock.Inlines.Add(new Run(" "));
                            
                            // Color method name
                            textBlock.Inlines.Add(new Run(methodName) { Foreground = MethodNameBrush });
                            
                            // Color parameters
                            ColorizeParametersPart(textBlock, afterParen);
                        }
                        
                        return textBlock;
                    }
                }
            }
            
            // If all else fails, just return as plain text
            textBlock.Inlines.Add(new Run(signature) { Foreground = DefaultBrush });
            return textBlock;
        }

        private TextBlock CreateColoredFieldProp(string declaration)
        {
            var textBlock = new TextBlock();
            var lastSpaceIndex = FindLastSpaceOutsideGenerics(declaration);

            if (lastSpaceIndex <= 0 || lastSpaceIndex >= declaration.Length - 1)
            {
                textBlock.Inlines.Add(new Run(declaration) { Foreground = DefaultBrush });
                return textBlock;
            }

            var typeText = declaration.Substring(0, lastSpaceIndex).Trim();
            var memberName = declaration.Substring(lastSpaceIndex + 1).Trim();

            AppendColoredType(textBlock, typeText);
            textBlock.Inlines.Add(new Run(" "));
            textBlock.Inlines.Add(new Run(memberName) { Foreground = DefaultBrush });
            return textBlock;
        }

        private int FindLastSpaceOutsideGenerics(string text)
        {
            int depth = 0;
            for (int i = text.Length - 1; i >= 0; i--)
            {
                char c = text[i];
                if (c == '>' || c == ']')
                    depth++;
                else if (c == '<' || c == '[')
                    depth--;
                else if (c == ' ' && depth == 0)
                    return i;
            }
            return -1;
        }

        private void ColorizeParameters(TextBlock textBlock, string parameters)
        {
            // Split parameters by comma, but be careful with generic types
            var paramList = SplitParameters(parameters);
            
            for (int i = 0; i < paramList.Count; i++)
            {
                if (i > 0)
                {
                    textBlock.Inlines.Add(new Run(", ") { Foreground = DefaultBrush });
                }

                ColorizeParameter(textBlock, paramList[i].Trim());
            }
        }

        private void ColorizeParametersPart(TextBlock textBlock, string paramsPart)
        {
            // Extract content between parentheses
            if (paramsPart.StartsWith("(") && paramsPart.EndsWith(")"))
            {
                textBlock.Inlines.Add(new Run("(") { Foreground = DefaultBrush });
                
                var innerParams = paramsPart.Substring(1, paramsPart.Length - 2);
                if (!string.IsNullOrEmpty(innerParams))
                {
                    ColorizeParameters(textBlock, innerParams);
                }
                
                textBlock.Inlines.Add(new Run(")") { Foreground = DefaultBrush });
            }
            else
            {
                textBlock.Inlines.Add(new Run(paramsPart) { Foreground = DefaultBrush });
            }
        }

        private System.Collections.Generic.List<string> SplitParameters(string parameters)
        {
            var result = new System.Collections.Generic.List<string>();
            var current = "";
            int depth = 0;
            
            for (int i = 0; i < parameters.Length; i++)
            {
                char c = parameters[i];
                
                if (c == '<' || c == '[' || c == '(')
                    depth++;
                else if (c == '>' || c == ']' || c == ')')
                    depth--;
                else if (c == ',' && depth == 0)
                {
                    result.Add(current);
                    current = "";
                    continue;
                }
                
                current += c;
            }
            
            if (!string.IsNullOrEmpty(current))
                result.Add(current);
                
            return result;
        }

        private void ColorizeParameter(TextBlock textBlock, string parameter)
        {
            // Pattern to match: type paramName
            var paramPattern = @"^(.+?)\s+([a-zA-Z_][a-zA-Z0-9_]*)$";
            var match = Regex.Match(parameter, paramPattern);
            
            if (match.Success)
            {
                var paramType = match.Groups[1].Value;
                var paramName = match.Groups[2].Value;
                
                // Color parameter type based on semantic kind
                AppendColoredType(textBlock, paramType);
                textBlock.Inlines.Add(new Run(" "));
                
                // Color parameter name (gray)
                textBlock.Inlines.Add(new Run(paramName) { Foreground = ParameterNameBrush });
            }
            else
            {
                // No parameter name, just type (color by semantic kind)
                AppendColoredType(textBlock, parameter);
            }
        }

        private void AppendColoredType(TextBlock textBlock, string typeText)
        {
            var current = "";

            foreach (var c in typeText)
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '`')
                {
                    current += c;
                    continue;
                }

                FlushTypeToken(textBlock, current);
                current = "";
                textBlock.Inlines.Add(new Run(c.ToString()) { Foreground = DefaultBrush });
            }

            FlushTypeToken(textBlock, current);
        }

        private void FlushTypeToken(TextBlock textBlock, string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return;
            }

            var brush = IsPrimitiveTypeToken(token) ? PrimitiveTypeBrush : ClassTypeBrush;
            textBlock.Inlines.Add(new Run(token) { Foreground = brush });
        }

        private bool IsPrimitiveTypeToken(string token)
        {
            return PrimitiveTypes.Contains(token) || token.EndsWith("?", StringComparison.Ordinal);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}