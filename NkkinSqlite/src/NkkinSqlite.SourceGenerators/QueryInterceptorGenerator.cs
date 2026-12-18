//
// Copyright (c) 2024 Nkkin
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.

#pragma warning disable RSEXPERIMENTAL002 // GetInterceptableLocation (stable since C# 13 / Roslyn 4.12)

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NkkinSqlite.SourceGenerators;

/// <summary>
/// Intercepts LINQ queries written inline as <c>db.Table&lt;T&gt;().Where(...)...First()</c> so that each call site
/// keeps its SQL translation in a static field: the query is translated once per call site instead of on every call.
/// </summary>
/// <remarks>
/// <para>
/// Only active when the compilation enables interceptors for the <c>NkkinSqlite.Generated</c> namespace (the
/// package's build props do this) and the MSBuild property <c>NkkinSqliteInterceptors</c> is not <c>false</c>.
/// </para>
/// <para>
/// The interceptor does not change what runs: it forwards to the same operator after attaching a
/// <c>SQLiteQuerySite</c>, and the library's translator still produces the SQL, so behaviour is identical with or
/// without the generator.
/// </para>
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class QueryInterceptorGenerator : IIncrementalGenerator
{
    private const string GeneratedNamespace = "NkkinSqlite.Generated";

    private static readonly ImmutableHashSet<string> Terminals = ImmutableHashSet.Create(
        "First", "FirstOrDefault", "Single", "SingleOrDefault", "ToList", "Count", "Any", "Delete",
        "ToListAsync", "CountAsync", "AnyAsync", "AsEnumerable", "ToAsyncEnumerable");

    private static readonly ImmutableHashSet<string> ChainOperators = ImmutableHashSet.Create(
        "Where", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Take", "Skip");

    private static readonly ImmutableHashSet<string> LambdaOperators = ImmutableHashSet.Create(
        "Where", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending");

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var enabled = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) =>
                !options.GlobalOptions.TryGetValue("build_property.NkkinSqliteInterceptors", out var value) ||
                !string.Equals(value?.Trim(), "false", StringComparison.OrdinalIgnoreCase))
            .Combine(context.ParseOptionsProvider.Select(static (options, _) => InterceptorsEnabled(options)))
            .Select(static (pair, _) => pair.Left && pair.Right);

        var sites = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } &&
                                    Terminals.Contains(access.Name.Identifier.ValueText),
                static (ctx, ct) => GetCallSite(ctx, ct))
            .Where(static site => site != null)
            .Select(static (site, _) => site!)
            .Collect();

        context.RegisterSourceOutput(sites.Combine(enabled), static (spc, pair) =>
        {
            if (!pair.Right || pair.Left.IsDefaultOrEmpty)
                return;
            spc.AddSource("NkkinSqlite_QueryInterceptors.g.cs", Emit(pair.Left));
        });
    }

    private static bool InterceptorsEnabled(ParseOptions options)
    {
        foreach (var key in new[] { "InterceptorsNamespaces", "InterceptorsPreviewNamespaces" })
        {
            if (options.Features.TryGetValue(key, out var namespaces) &&
                namespaces.Split(';').Any(n => string.Equals(n.Trim(), GeneratedNamespace, StringComparison.Ordinal)))
            {
                return true;
            }
        }
        return false;
    }

    private static CallSite? GetCallSite(GeneratorSyntaxContext context, CancellationToken ct)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        var model = context.SemanticModel;
        if (model.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol method || method.IsStatic || !IsTableQuery(method.ContainingType))
            return null;

        // Never intercept inside an expression tree (e.g. a compiled query's lambda): the compiler would put the
        // interceptor into the tree, changing what the expression describes.
        if (IsInsideExpressionTree(invocation, model, ct))
            return null;

        // The generated code names NkkinSqlite types through global::, which an extern-aliased reference hides.
        if (model.Compilation.GetMetadataReference(method.ContainingAssembly) is { Properties.Aliases: { IsDefaultOrEmpty: false } aliases } &&
            !aliases.Contains("global"))
        {
            return null;
        }

        var entity = method.ContainingType.TypeArguments[0];
        if (!IsNameable(entity))
            return null;

        // Predicate overloads (Any(pred), Delete(pred)) must also be written inline for the shape to be fixed.
        if (method.Name is "Any" or "Delete" && invocation.ArgumentList.Arguments.Count == 1 &&
            invocation.ArgumentList.Arguments[0].Expression is not LambdaExpressionSyntax)
        {
            return null;
        }

        // The receiver must be one inline chain back to Table<T>(): only then does every call share one shape.
        var receiver = ((MemberAccessExpressionSyntax)invocation.Expression).Expression;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (receiver is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } call)
                return null;
            var name = access.Name.Identifier.ValueText;
            if (name == "Table" && access.Name is GenericNameSyntax && call.ArgumentList.Arguments.Count == 0)
            {
                if (model.GetSymbolInfo(call, ct).Symbol is not IMethodSymbol table ||
                    table.ContainingType?.ContainingNamespace?.ToDisplayString() != "NkkinSqlite" ||
                    table.ContainingType.Name is not ("SQLiteConnection" or "SQLiteAsyncConnection"))
                {
                    return null;
                }
                break;
            }
            if (!ChainOperators.Contains(name))
                return null;
            if (LambdaOperators.Contains(name) &&
                (call.ArgumentList.Arguments.Count != 1 || call.ArgumentList.Arguments[0].Expression is not LambdaExpressionSyntax))
            {
                return null;
            }
            if (model.GetSymbolInfo(call, ct).Symbol is not IMethodSymbol op || !IsTableQuery(op.ContainingType))
                return null;
            receiver = access.Expression;
        }

        var location = model.GetInterceptableLocation(invocation, ct);
        if (location == null)
            return null;

        var format = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        var parameters = method.Parameters
            .Select(p => new Parameter(p.Type.ToDisplayString(format), "@" + p.Name, p.RefKind == RefKind.None ? "" : p.RefKind.ToString().ToLowerInvariant() + " "))
            .ToImmutableArray();

        return new CallSite(
            method.Name,
            method.ContainingType.ToDisplayString(format),
            method.ReturnType.ToDisplayString(format),
            new EquatableArray<Parameter>(parameters),
            location.Version,
            location.Data,
            location.GetDisplayLocation());
    }

    private static bool IsInsideExpressionTree(SyntaxNode node, SemanticModel model, CancellationToken ct)
    {
        for (var current = node.Parent; current != null; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax lambda &&
                model.GetTypeInfo(lambda, ct).ConvertedType is INamedTypeSymbol converted &&
                IsExpressionType(converted))
            {
                return true;
            }
            if (current is QueryExpressionSyntax)
                return true; // query syntax: its lambdas are implicit, be conservative
            if (current is MemberDeclarationSyntax)
                break;
        }
        return false;

        static bool IsExpressionType(INamedTypeSymbol? type)
        {
            for (; type != null; type = type.BaseType)
            {
                if (type.ContainingNamespace?.ToDisplayString() == "System.Linq.Expressions" &&
                    type.Name is "Expression" or "LambdaExpression")
                {
                    return true;
                }
            }
            return false;
        }
    }

    private static bool IsTableQuery(INamedTypeSymbol? type) =>
        type is { Name: "TableQuery", Arity: 1 } && type.ContainingNamespace?.ToDisplayString() == "NkkinSqlite";

    /// <summary>The entity type must be closed and accessible from a top-level generated class.</summary>
    private static bool IsNameable(ITypeSymbol type)
    {
        switch (type)
        {
            case ITypeParameterSymbol:
            case IErrorTypeSymbol:
                return false;
            case IArrayTypeSymbol array:
                return IsNameable(array.ElementType);
            case INamedTypeSymbol named:
                for (ISymbol? s = named; s is INamedTypeSymbol t; s = s.ContainingType)
                {
                    if (t.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal ||
                        t.IsFileLocal || t.IsAnonymousType)
                    {
                        return false;
                    }
                    foreach (var argument in t.TypeArguments)
                    {
                        if (!IsNameable(argument))
                            return false;
                    }
                }
                return true;
            default:
                return false;
        }
    }

    private static string Emit(ImmutableArray<CallSite> sites)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("// Interceptors that cache the SQL translation of inline NkkinSqlite LINQ queries per call site.");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("#pragma warning disable");
        sb.AppendLine();
        sb.AppendLine("namespace System.Runtime.CompilerServices");
        sb.AppendLine("{");
        sb.AppendLine("    [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]");
        sb.AppendLine("    file sealed class InterceptsLocationAttribute : global::System.Attribute");
        sb.AppendLine("    {");
        sb.AppendLine("        public InterceptsLocationAttribute(int version, string data) { }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("namespace " + GeneratedNamespace);
        sb.AppendLine("{");
        sb.AppendLine("    file static class NkkinSqliteQueryInterceptors");
        sb.AppendLine("    {");

        var ordered = sites.OrderBy(s => s.Data, StringComparer.Ordinal).ToArray();
        for (var i = 0; i < ordered.Length; i++)
        {
            var site = ordered[i];
            sb.AppendLine($"        private static readonly global::NkkinSqlite.SQLiteQuerySite s_site{i} = new();");
            sb.AppendLine();
            sb.AppendLine($"        // {site.DisplayLocation.Replace('\r', ' ').Replace('\n', ' ')}");
            sb.AppendLine($"        [global::System.Runtime.CompilerServices.InterceptsLocation({site.Version}, \"{site.Data}\")]");
            sb.Append($"        internal static {site.ReturnType} {site.Method}_{i}(this {site.ReceiverType} query");
            foreach (var p in site.Parameters)
                sb.Append($", {p.RefKind}{p.Type} {p.Name}");
            sb.AppendLine(")");
            sb.Append($"            => query.WithQuerySite(s_site{i}).{site.Method}(");
            sb.Append(string.Join(", ", site.Parameters.Select(p => p.RefKind + p.Name)));
            sb.AppendLine(");");
            sb.AppendLine();
        }

        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private sealed record Parameter(string Type, string Name, string RefKind);

    private sealed record CallSite(
        string Method,
        string ReceiverType,
        string ReturnType,
        EquatableArray<Parameter> Parameters,
        int Version,
        string Data,
        string DisplayLocation);

    /// <summary>Value-equality wrapper so the incremental pipeline can cache call sites.</summary>
    private readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IEnumerable<T>
        where T : IEquatable<T>
    {
        private readonly ImmutableArray<T> _items;

        public EquatableArray(ImmutableArray<T> items) => _items = items;

        public bool Equals(EquatableArray<T> other)
        {
            if (_items.Length != other._items.Length)
                return false;
            for (var i = 0; i < _items.Length; i++)
            {
                if (!_items[i].Equals(other._items[i]))
                    return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            var hash = 17;
            foreach (var item in _items)
                hash = (hash * 31) + item.GetHashCode();
            return hash;
        }

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
