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

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace NkkinSqlite.SourceGenerators;

/// <summary>
/// Source generator that creates ISQLiteTableMapping<T> implementations for entity types
/// marked with [GenerateTableMapping] attribute.
/// </summary>
[Generator]
public sealed class TableMappingGenerator : IIncrementalGenerator
{
    private const string GenerateTableMappingAttributeName = "NkkinSqlite.GenerateTableMappingAttribute";
    private const string ISQLiteTableMappingInterfaceName = "NkkinSqlite.ISQLiteTableMapping";
    private const string TableAttributeName = "NkkinSqlite.TableAttribute";
    private const string ColumnAttributeName = "NkkinSqlite.ColumnAttribute";
    private const string PrimaryKeyAttributeName = "NkkinSqlite.PrimaryKeyAttribute";
    private const string AutoIncrementAttributeName = "NkkinSqlite.AutoIncrementAttribute";
    private const string IgnoreAttributeName = "NkkinSqlite.IgnoreAttribute";
    private const string IndexedAttributeName = "NkkinSqlite.IndexedAttribute";
    private const string UniqueAttributeName = "NkkinSqlite.UniqueAttribute";
    private const string MaxLengthAttributeName = "NkkinSqlite.MaxLengthAttribute";
    private const string CollationAttributeName = "NkkinSqlite.CollationAttribute";
    private const string NotNullAttributeName = "NkkinSqlite.NotNullAttribute";
    private const string StoreAsTextAttributeName = "NkkinSqlite.StoreAsTextAttribute";
    private const string ForeignKeyAttributeName = "NkkinSqlite.ForeignKeyAttribute";
    private const string CheckAttributeName = "NkkinSqlite.CheckAttribute";
    private const string CreateFlagsTypeName = "NkkinSqlite.CreateFlags";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Find all classes with [GenerateTableMapping]: ForAttributeWithMetadataName uses the compiler's attribute index,
        // so the IDE does not re-run the predicate for every class declaration on every edit.
        var entityDeclarations = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                GenerateTableMappingAttributeName,
                predicate: static (node, _) => IsCandidateClass(node),
                transform: static (ctx, _) => GetEntityInfo(ctx.TargetNode, ctx.SemanticModel))
            .Where(static info => info is not null);

        // Combine with compilation for semantic analysis
        var entityInfos = context.CompilationProvider.Combine(entityDeclarations.Collect());

        // Generate the source
        context.RegisterSourceOutput(entityInfos, static (ctx, source) => Execute(source.Left, source.Right, ctx));
    }

    private static bool IsCandidateClass(SyntaxNode node)
    {
        return node is ClassDeclarationSyntax classDecl &&
               classDecl.AttributeLists.Count > 0 &&
               classDecl.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword));
    }

    private static EntityInfo? GetEntityInfo(SyntaxNode node, SemanticModel semanticModel)
    {
        var classDecl = (ClassDeclarationSyntax)node;

        var symbol = semanticModel.GetDeclaredSymbol(classDecl);
        if (symbol == null)
            return null;

        // Check for [GenerateTableMapping] attribute
        var generateAttr = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == GenerateTableMappingAttributeName);

        if (generateAttr == null)
            return null;

        // Get create flags from attribute
        var createFlags = CreateFlags.None;
        if (generateAttr.ConstructorArguments.Length > 0 &&
            generateAttr.ConstructorArguments[0].Value is int flagsValue)
        {
            createFlags = (CreateFlags)flagsValue;
        }
        else if (generateAttr.NamedArguments.Length > 0)
        {
            var flagsArg = generateAttr.NamedArguments.FirstOrDefault(kvp => kvp.Key == "CreateFlags");
            if (flagsArg.Value.Value is int namedFlagsValue)
            {
                createFlags = (CreateFlags)namedFlagsValue;
            }
        }

        return new EntityInfo
        {
            Symbol = symbol,
            ClassDeclaration = classDecl,
            CreateFlags = createFlags,
            Namespace = symbol.ContainingNamespace.ToDisplayString(),
            TypeName = symbol.Name,
            FullTypeName = symbol.ToDisplayString(),
            IsGeneric = symbol.TypeParameters.Length > 0
        };
    }

    private static void Execute(Compilation compilation, ImmutableArray<EntityInfo?> entityInfos, SourceProductionContext context)
    {
        var registered = new List<EntityInfo>();
        foreach (var entityInfo in entityInfos)
        {
            if (entityInfo == null || entityInfo.IsGeneric)
                continue;

            try
            {
                var source = GenerateMappingClass(compilation, entityInfo);
                var fileName = $"{entityInfo.FullTypeName.Replace(".", "_").Replace("<", "_").Replace(">", "_")}_TableMapping.g.cs";
                context.AddSource(fileName, SourceText.From(source, Encoding.UTF8));
                registered.Add(entityInfo);
            }
            catch (Exception ex)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    new DiagnosticDescriptor(
                        "NKKIN001",
                        "Table Mapping Generation Error",
                        "Failed to generate table mapping for {0}: {1}",
                        "NkkinSqlite.Generator",
                        DiagnosticSeverity.Error,
                        true),
                    Location.None,
                    entityInfo.FullTypeName,
                    ex.Message));
            }
        }

        if (registered.Count > 0)
            context.AddSource("NkkinSqlite_GeneratedMappingRegistration.g.cs", SourceText.From(GenerateRegistration(registered), Encoding.UTF8));
    }

    /// <summary>
    /// Registers every generated mapping from a module initializer, so the runtime finds them without reflection-based
    /// type lookup (which NativeAOT trimming would break: the generated classes are otherwise unreferenced).
    /// </summary>
    private static string GenerateRegistration(List<EntityInfo> entities)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("#pragma warning disable CA2255 // module initializers are intended here: registration must precede first use");
        sb.AppendLine("namespace NkkinSqlite.Generated;");
        sb.AppendLine();
        sb.AppendLine("[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"NkkinSqlite.SourceGenerators\", \"2.0.0\")]");
        sb.AppendLine("internal static class NkkinSqliteGeneratedMappingRegistration");
        sb.AppendLine("{");
        sb.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("    internal static void Register()");
        sb.AppendLine("    {");
        foreach (var entity in entities)
        {
            var mappingType = string.IsNullOrEmpty(entity.Namespace) || entity.Symbol.ContainingNamespace.IsGlobalNamespace
                ? $"global::{entity.TypeName}TableMapping"
                : $"global::{entity.Namespace}.{entity.TypeName}TableMapping";
            sb.AppendLine($"        global::NkkinSqlite.SQLiteGeneratedMappings.Register(typeof(global::{entity.FullTypeName}), static () => new {mappingType}());");
        }
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string GenerateMappingClass(Compilation compilation, EntityInfo entity)
    {
        var members = GetMappableMembers(compilation, entity.Symbol, entity.CreateFlags);
        var columns = members.Select(m => GenerateColumnInfo(compilation, m, entity.CreateFlags)).ToArray();

        var pkColumn = columns.FirstOrDefault(c => c.IsPK);
        var autoPkColumn = columns.FirstOrDefault(c => c.IsAutoInc && c.IsPK);
        var hasAutoIncPK = autoPkColumn != null;

        var insertColumns = columns.Where(c => !c.IsAutoInc).ToArray();
        var insertOrReplaceColumns = columns;

        var tableName = GetTableName(compilation, entity.Symbol);
        var withoutRowId = GetWithoutRowId(compilation, entity.Symbol);

        var pkName = pkColumn?.Name ?? "Id";
        var getByPrimaryKeySql = pkColumn != null
            ? $"select * from \"{tableName}\" where \"{pkName}\" = ?"
            : $"select * from \"{tableName}\" limit 1";

        var mapMethod = entity.TypeName.StartsWith("ValueTuple`") ? "ByPosition" : "ByName";

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Immutable;");
        sb.AppendLine("using System.Runtime.CompilerServices;");
        // Provider-agnostic: NkkinSoft.Sqlite (SQLitePCLRaw) or NkkinSoft.Sqlite.RawProvider (native fork).
        if (compilation.GetTypeByMetadataName("SQLitePCL.raw") != null)
        {
            sb.AppendLine("using SQLitePCL;");
        }
        else
        {
            sb.AppendLine("using sqlite3_stmt = NkkinSqlite.Native.StatementHandle;");
        }
        sb.AppendLine("using NkkinSqlite;");
        sb.AppendLine();

        if (!string.IsNullOrEmpty(entity.Namespace) && entity.Namespace != "<global namespace>")
        {
            sb.AppendLine($"namespace {entity.Namespace};");
            sb.AppendLine();
        }

        sb.AppendLine($"/// <summary>");
        sb.AppendLine($"/// Compile-time generated table mapping for <see cref=\"{entity.FullTypeName}\"/>");
        sb.AppendLine($"/// </summary>");
        sb.AppendLine($"[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"NkkinSqlite.SourceGenerators\", \"1.0.0\")]");
        sb.AppendLine($"internal sealed class {entity.TypeName}TableMapping : ISQLiteTableMapping<{entity.FullTypeName}>, ISQLiteGeneratedMapping");
        sb.AppendLine("{");

        // TableName
        sb.AppendLine($@"    public string TableName => ""{tableName}"";");

        // WithoutRowId
        sb.AppendLine($@"    public bool WithoutRowId => {withoutRowId.ToString().ToLower()};");

        // Columns
        sb.AppendLine("    public ImmutableArray<TableMapping.Column> Columns =>");
        sb.AppendLine("        ImmutableArray.Create<TableMapping.Column>(");
        foreach (var col in columns)
        {
            sb.AppendLine($"            {col.FieldName}{(col == columns.Last() ? "" : ",")}");
        }
        sb.AppendLine("        );");

        // PK
        if (pkColumn != null)
        {
            sb.AppendLine($@"    public TableMapping.Column? PK => {pkColumn.FieldName};");
        }
        else
        {
            sb.AppendLine("    public TableMapping.Column? PK => null;");
        }

        // GetByPrimaryKeySql
        sb.AppendLine($"    public string GetByPrimaryKeySql => {SymbolDisplay.FormatLiteral(getByPrimaryKeySql, true)};");

        // AutoPk
        if (autoPkColumn != null)
        {
            sb.AppendLine($@"    public TableMapping.Column? AutoPk => {autoPkColumn.FieldName};");
        }
        else
        {
            sb.AppendLine("    public TableMapping.Column? AutoPk => null;");
        }

        // HasAutoIncPK
        sb.AppendLine($@"    public bool HasAutoIncPK => {hasAutoIncPK.ToString().ToLower()};");

        // InsertColumns
        sb.AppendLine("    public ImmutableArray<TableMapping.Column> InsertColumns =>");
        sb.AppendLine("        ImmutableArray.Create<TableMapping.Column>(");
        foreach (var col in insertColumns)
        {
            sb.AppendLine($"            {col.FieldName}{(col == insertColumns.Last() ? "" : ",")}");
        }
        sb.AppendLine("        );");

        // InsertOrReplaceColumns
        sb.AppendLine("    public ImmutableArray<TableMapping.Column> InsertOrReplaceColumns =>");
        sb.AppendLine("        ImmutableArray.Create<TableMapping.Column>(");
        foreach (var col in insertOrReplaceColumns)
        {
            sb.AppendLine($"            {col.FieldName}{(col == insertOrReplaceColumns.Last() ? "" : ",")}");
        }
        sb.AppendLine("        );");

        // Static column fields
        foreach (var col in columns)
        {
            sb.AppendLine($"    private static readonly TableMapping.Column {col.FieldName} = {col.ConstructorCall};");
        }

        sb.AppendLine();

        // CreateInstance
        sb.AppendLine($@"    public {entity.FullTypeName} CreateInstance() => new {entity.FullTypeName}();");

        // ISQLiteGeneratedMapping: reflection-free metadata + typed column readers (the NativeAOT fast path)
        sb.AppendLine($@"    public global::System.Type MappedType => typeof({entity.FullTypeName});");
        sb.AppendLine($@"    object ISQLiteGeneratedMapping.CreateInstance() => new {entity.FullTypeName}();");
        sb.AppendLine("    public void ReadColumn(object instance, int column, SQLiteRow row, int ordinal)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (row.IsNull(ordinal)) return; // NULL leaves the member untouched");
        sb.AppendLine($"        var obj = ({entity.FullTypeName})instance;");
        sb.AppendLine("        switch (column)");
        sb.AppendLine("        {");
        for (int i = 0; i < columns.Length; i++)
        {
            sb.AppendLine($"            case {i}: obj.@{columns[i].PropertyName} = {GenerateRowReadExpression(columns[i])}; break;");
        }
        sb.AppendLine("        }");
        sb.AppendLine("    }");

        // Whole-row reader: one interface call per row; SELECT * (columns in declaration order) reads straight through.
        sb.AppendLine("    object ISQLiteGeneratedMapping.ReadRow(SQLiteRow row, global::System.ReadOnlySpan<int> columnMap, bool inOrder)");
        sb.AppendLine("    {");
        sb.AppendLine($"        var obj = new {entity.FullTypeName}();");
        sb.AppendLine("        if (inOrder)");
        sb.AppendLine("        {");
        for (int i = 0; i < columns.Length; i++)
        {
            sb.AppendLine($"            {{ const int ordinal = {i}; if (!row.IsNull(ordinal)) obj.@{columns[i].PropertyName} = {GenerateRowReadExpression(columns[i])}; }}");
        }
        sb.AppendLine("            return obj;");
        sb.AppendLine("        }");
        sb.AppendLine("        for (var ordinal = 0; ordinal < columnMap.Length; ordinal++)");
        sb.AppendLine("        {");
        sb.AppendLine("            var column = columnMap[ordinal];");
        sb.AppendLine("            if (column < 0 || row.IsNull(ordinal)) continue; // NULL leaves the member untouched");
        sb.AppendLine("            switch (column)");
        sb.AppendLine("            {");
        for (int i = 0; i < columns.Length; i++)
        {
            sb.AppendLine($"                case {i}: obj.@{columns[i].PropertyName} = {GenerateRowReadExpression(columns[i])}; break;");
        }
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("        return obj;");
        sb.AppendLine("    }");

        // SetAutoIncPK
        if (hasAutoIncPK && autoPkColumn != null)
        {
            sb.AppendLine($@"    public void SetAutoIncPK({entity.FullTypeName} obj, long id) => obj.@{autoPkColumn.PropertyName} = checked(({autoPkColumn.ClrTypeName})id);");
        }
        else
        {
            sb.AppendLine($"    public void SetAutoIncPK({entity.FullTypeName} obj, long id) {{ }}");
        }

        // Reflection-free NativeAOT insert/update binders (shared by InsertPlan when dynamic code is unavailable)
        sb.AppendLine("    bool ISQLiteGeneratedMapping.SupportsGeneratedBind => true;");
        sb.AppendLine("    bool ISQLiteGeneratedMapping.TrySetAutoIncPk(object instance, long id)");
        sb.AppendLine("    {");
        if (hasAutoIncPK && autoPkColumn != null)
        {
            sb.AppendLine($"        (({entity.FullTypeName})instance).@{autoPkColumn.PropertyName} = checked(({autoPkColumn.ClrTypeName})id);");
            sb.AppendLine("        return true;");
        }
        else
        {
            sb.AppendLine("        return false;");
        }
        sb.AppendLine("    }");
        sb.AppendLine("    void ISQLiteGeneratedMapping.BindInsert(object instance, SQLiteBindTarget target, int baseIndex, bool replacing)");
        sb.AppendLine("    {");
        sb.AppendLine($"        var obj = ({entity.FullTypeName})instance;");
        sb.AppendLine("        if (replacing)");
        sb.AppendLine("        {");
        for (int i = 0; i < insertOrReplaceColumns.Length; i++)
            sb.AppendLine($"            {GenerateBindStatement(insertOrReplaceColumns[i], i + 1, "r")}");
        sb.AppendLine("        }");
        sb.AppendLine("        else");
        sb.AppendLine("        {");
        for (int i = 0; i < insertColumns.Length; i++)
            sb.AppendLine($"            {GenerateBindStatement(insertColumns[i], i + 1, "i")}");
        sb.AppendLine("        }");
        sb.AppendLine("    }");

        ColumnInfo[] updateColumns = pkColumn != null
            ? columns.Where(c => c != pkColumn).Concat([pkColumn]).ToArray()
            : [];
        if (updateColumns.Length == 1 && pkColumn != null && columns.Length > 0)
            updateColumns = [.. columns, pkColumn];
        sb.AppendLine("    void ISQLiteGeneratedMapping.BindUpdate(object instance, SQLiteBindTarget target, int baseIndex)");
        sb.AppendLine("    {");
        sb.AppendLine($"        var obj = ({entity.FullTypeName})instance;");
        for (int i = 0; i < updateColumns.Length; i++)
            sb.AppendLine($"        {GenerateBindStatement(updateColumns[i], i + 1, "u")}");
        sb.AppendLine("    }");

        // Positional statement helpers of ISQLiteTableMapping<T>. The runtime never calls them (it reads through
        // ISQLiteGeneratedMapping.ReadColumn, which maps by column name); the previous generated bodies did not
        // compile for common member types, so they are now explicit stubs.
        const string positionalNotSupported = "throw new global::System.NotSupportedException(\"Generated mappings are read through ISQLiteGeneratedMapping.ReadColumn; use the connection APIs.\");";
        sb.AppendLine($@"    public {entity.FullTypeName} ReadFromStatement(sqlite3_stmt stmt) => {positionalNotSupported}");
        sb.AppendLine($@"    public void BindToStatement(sqlite3_stmt stmt, {entity.FullTypeName} obj) => {positionalNotSupported}");
        sb.AppendLine($@"    public void BindToInsertStatement(sqlite3_stmt stmt, {entity.FullTypeName} obj) => {positionalNotSupported}");
        sb.AppendLine($@"    public void BindToInsertOrReplaceStatement(sqlite3_stmt stmt, {entity.FullTypeName} obj) => {positionalNotSupported}");

        // GetCreateTableSql
        sb.AppendLine($@"    public string GetCreateTableSql(bool storeDateTimeAsTicks, bool storeTimeSpanAsTicks)");
        sb.AppendLine("    {");
        sb.AppendLine($"        var sb = new System.Text.StringBuilder();");
        sb.AppendLine($"        sb.Append({SymbolDisplay.FormatLiteral("create table if not exists \"" + tableName.Replace("\"", "\"\"") + "\" (", true)});");
        sb.AppendLine();

        for (int i = 0; i < columns.Length; i++)
        {
            var col = columns[i];
            sb.AppendLine($"        sb.Append({col.GetSqlDeclCall});");
            if (i < columns.Length - 1)
            {
                sb.AppendLine($@"        sb.Append("","");");
            }
            sb.AppendLine();
        }


        sb.AppendLine($@"        sb.Append("")"");");
        if (withoutRowId)
        {
            sb.AppendLine($@"        sb.Append("" without rowid"");");
        }
        sb.AppendLine("        return sb.ToString();");
        sb.AppendLine("    }");

        // GetCreateIndexSql
        sb.AppendLine("    public ImmutableArray<string> GetCreateIndexSql()");
        sb.AppendLine("    {");
        var indexGroups = GetIndexGroups(columns);
        if (indexGroups.Count > 0)
        {
            sb.AppendLine("        var builder = ImmutableArray.CreateBuilder<string>();");
            foreach (var group in indexGroups)
            {
                var columnsList = string.Join("\", \"", group.Columns.Select(c => c.Name));
                var unique = group.Unique ? "unique " : "";
                var indexName = group.Name;
                sb.AppendLine($@"        builder.Add($""create {unique}index if not exists \""{indexName}\"" on \""{tableName}\""(\""{columnsList}\"")"");");
            }
            sb.AppendLine("        return builder.ToImmutable();");
        }
        else
        {
            sb.AppendLine("        return ImmutableArray<string>.Empty;");
        }
        sb.AppendLine("    }");

        sb.AppendLine("}");

        return sb.ToString();
    }

    private static string GetTableName(Compilation compilation, INamedTypeSymbol symbol)
    {
        var tableAttr = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == TableAttributeName);

        if (tableAttr?.ConstructorArguments.Length > 0)
        {
            TypedConstant val = tableAttr.ConstructorArguments[0];
            var str = val.IsNull ? null : val.Value?.ToString();
            return str ?? symbol.Name;
        }

        var nameArg = tableAttr?.NamedArguments.FirstOrDefault(kvp => kvp.Key == "Name");
        if (nameArg.HasValue)
        {
            TypedConstant val = nameArg.Value.Value;
            var str = val.IsNull ? null : val.Value?.ToString();
            return str ?? symbol.Name;
        }

        return symbol.Name;
    }

    private static bool GetWithoutRowId(Compilation compilation, INamedTypeSymbol symbol)
    {
        var tableAttr = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == TableAttributeName);

        var withoutRowIdArg = tableAttr?.NamedArguments.FirstOrDefault(kvp => kvp.Key == "WithoutRowId");
        if (withoutRowIdArg.HasValue && withoutRowIdArg.Value.Value.Kind == TypedConstantKind.Primitive && withoutRowIdArg.Value.Value.Value is bool b)
            return b;

        return false;
    }

    private static ImmutableArray<MemberInfo> GetMappableMembers(Compilation compilation, INamedTypeSymbol symbol, CreateFlags createFlags)
    {
        var members = new List<MemberInfo>();
        var memberNames = new HashSet<string>();

        var currentType = symbol;
        while (currentType != null && currentType.SpecialType != SpecialType.System_Object)
        {
            foreach (var member in currentType.GetMembers())
            {
                if (member.DeclaredAccessibility != Accessibility.Public)
                    continue;
                if (member.IsStatic)
                    continue;
                if (memberNames.Contains(member.Name))
                    continue;

                // Check for [Ignore] attribute
                if (member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == IgnoreAttributeName))
                    continue;

                if (member is IPropertySymbol prop)
                {
                    if (!prop.IsIndexer && prop.GetMethod != null && prop.SetMethod is { IsInitOnly: false } &&
                        !prop.GetMethod.IsStatic && !prop.SetMethod.IsStatic &&
                        prop.GetMethod.DeclaredAccessibility == Accessibility.Public &&
                        prop.SetMethod.DeclaredAccessibility == Accessibility.Public)
                    {
                        members.Add(new MemberInfo
                        {
                            Name = member.Name,
                            Type = prop.Type,
                            IsProperty = true,
                            Symbol = member
                        });
                        memberNames.Add(member.Name);
                    }
                }
                else if (member is IFieldSymbol field)
                {
                    if (!field.IsConst && !field.IsReadOnly)
                    {
                        members.Add(new MemberInfo
                        {
                            Name = member.Name,
                            Type = field.Type,
                            IsProperty = false,
                            Symbol = member
                        });
                        memberNames.Add(member.Name);
                    }
                }
            }
            currentType = currentType.BaseType;
        }

        return [.. members];
    }

    private static ColumnInfo GenerateColumnInfo(Compilation compilation, MemberInfo member, CreateFlags createFlags)
    {
        var symbol = member.Symbol!;
        var memberType = member.Type;

        // Column attribute
        var colAttr = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ColumnAttributeName);

        string columnName;
        if (colAttr?.ConstructorArguments.Length > 0)
        {
            TypedConstant val = colAttr.ConstructorArguments[0];
            var str = val.IsNull ? null : val.Value?.ToString();
            columnName = str ?? member.Name;
        }
        else
        {
            var nameArg = colAttr?.NamedArguments.FirstOrDefault(kvp => kvp.Key == "Name");
            if (nameArg.HasValue)
            {
                TypedConstant val = nameArg.Value.Value;
                var str = val.IsNull ? null : val.Value?.ToString();
                columnName = str ?? member.Name;
            }
            else
            {
                columnName = member.Name;
            }
        }

        // Primary key
        var isPkAttr = symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == PrimaryKeyAttributeName);
        var isImplicitPk = (createFlags & CreateFlags.ImplicitPK) != 0 &&
                           string.Equals(member.Name, "Id", StringComparison.OrdinalIgnoreCase);
        var isPK = isPkAttr || isImplicitPk;

        // Auto increment
        var isAutoAttr = symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == AutoIncrementAttributeName);
        var isImplicitAuto = isPK && (createFlags & CreateFlags.AutoIncPK) != 0;
        var isAuto = isAutoAttr || isImplicitAuto;

        // IsAutoGuid
        var isAutoGuid = isAuto && memberType.ToDisplayString() == "System.Guid";

        // Indices
        var indices = symbol.GetAttributes()
            .Where(a => a.AttributeClass?.ToDisplayString() == IndexedAttributeName)
            .Select(a => new IndexInfo
            {
                Name = a.NamedArguments.FirstOrDefault(kvp => kvp.Key == "Name").Value.Value?.ToString(),
                Unique = a.NamedArguments.FirstOrDefault(kvp => kvp.Key == "Unique").Value.Value is true,
                Order = a.NamedArguments.FirstOrDefault(kvp => kvp.Key == "Order").Value.Value is int order ? order : 0
            })
            .ToArray();

        // Implicit index
        if (indices.Length == 0 && !isPK &&
            (createFlags & CreateFlags.ImplicitIndex) != 0 &&
            member.Name.EndsWith("Id", StringComparison.OrdinalIgnoreCase))
        {
            indices = [new IndexInfo { Name = null, Unique = false, Order = 0 }];
        }

        // NotNull
        var isMarkedNotNull = symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == NotNullAttributeName);
        var isNullable = !(isPK || isMarkedNotNull);

        // MaxLength
        var maxLenAttr = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == MaxLengthAttributeName);
        var maxLength = maxLenAttr?.ConstructorArguments.Length > 0 && maxLenAttr.ConstructorArguments[0].Value is int len ? len
            : maxLenAttr?.NamedArguments.FirstOrDefault(kvp => kvp.Key == "Value").Value.Value is int namedLen ? namedLen
            : (int?)null;

        // Collation
        var collationAttr = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == CollationAttributeName);
        var collation = collationAttr?.ConstructorArguments.Length > 0 ? collationAttr.ConstructorArguments[0].Value?.ToString() ?? ""
            : collationAttr?.NamedArguments.FirstOrDefault(kvp => kvp.Key == "Value").Value.Value?.ToString() ?? "";

        // StoreAsText
        var storeAsText = memberType.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == StoreAsTextAttributeName);

        var underlyingType = GetUnderlyingType(memberType);
        var clrTypeName = GetTypeName(underlyingType);
        var fieldName = $"_{member.Name}_Column";

        var constructorCall = $"new TableMapping.Column(" +
            $@"""{columnName}"", " +
            $@"typeof({clrTypeName}), " +
            $@"""{collation}"", " +
            $"{isAuto.ToString().ToLower()}, " +
            $"{isAutoGuid.ToString().ToLower()}, " +
            $"{isPK.ToString().ToLower()}, " +
            $"ImmutableArray.Create<IndexedAttribute>({string.Join(", ", indices.Select(i => $"new IndexedAttribute {{ Name = {(i.Name != null ? $"\"{i.Name}\"" : "null")}, Unique = {i.Unique.ToString().ToLower()}, Order = {i.Order} }}"))}), " +
            $"{isNullable.ToString().ToLower()}, " +
            $"{maxLength?.ToString() ?? "null"}, " +
            $"{storeAsText.ToString().ToLower()}, " +
            $"{SymbolDisplay.FormatLiteral(member.Name, true)}, " +
            $"static obj => (({symbol.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})obj).@{member.Name}, " +
            $"static (obj, value) => (({symbol.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})obj).@{member.Name} = ({memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})value!)";

        var sqlDeclCall = $"Orm.SqlDecl({fieldName}, storeDateTimeAsTicks, storeTimeSpanAsTicks)";

        return new ColumnInfo
        {
            Name = columnName,
            PropertyName = member.Name,
            ClrTypeName = clrTypeName,
            FieldName = fieldName,
            ConstructorCall = constructorCall,
            GetSqlDeclCall = sqlDeclCall,
            IsPK = isPK,
            IsAutoInc = isAuto && !isAutoGuid,
            IsAutoGuid = isAutoGuid,
            Indices = indices,
            IsNullable = isNullable,
            MaxStringLength = maxLength,
            StoreAsText = storeAsText,
            UnderlyingType = underlyingType,
            IsNullableValueType = !SymbolEqualityComparer.Default.Equals(memberType, underlyingType)
        };
    }

    private static ITypeSymbol GetUnderlyingType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named &&
            named.IsGenericType &&
            named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return named.TypeArguments[0];
        }
        return type;
    }

    private static string GetTypeName(ITypeSymbol type)
    {
        // typeof(string?) is not valid C#: drop nullable reference annotations.
        type = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        return type.SpecialType switch
        {
            SpecialType.System_Boolean => "bool",
            SpecialType.System_Byte => "byte",
            SpecialType.System_SByte => "sbyte",
            SpecialType.System_Int16 => "short",
            SpecialType.System_UInt16 => "ushort",
            SpecialType.System_Int32 => "int",
            SpecialType.System_UInt32 => "uint",
            SpecialType.System_Int64 => "long",
            SpecialType.System_UInt64 => "ulong",
            SpecialType.System_Single => "float",
            SpecialType.System_Double => "double",
            SpecialType.System_Decimal => "decimal",
            SpecialType.System_String => "string",
            SpecialType.System_DateTime => "DateTime",
            _ when type.ToDisplayString() == "System.Guid" => "Guid",
            _ when type.TypeKind == TypeKind.Enum => type.ToDisplayString(),
            _ => type.ToDisplayString()
        };
    }

    /// <summary>Typed bind into <c>SQLiteBindTarget</c> (no boxing for primitives, strings and dates).</summary>
    private static string GenerateBindStatement(ColumnInfo col, int slot, string varPrefix)
    {
        var idx = $"baseIndex + {slot}";
        var access = $"obj.@{col.PropertyName}";
        var u = col.UnderlyingType;
        string? directCall(string valExpr) => u.SpecialType switch
        {
            SpecialType.System_Int32 or SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16
                => $"target.BindInt({idx}, (int){valExpr});",
            SpecialType.System_Boolean
                => $"target.BindInt({idx}, {valExpr} ? 1 : 0);",
            SpecialType.System_Int64 or SpecialType.System_UInt32
                => $"target.BindInt64({idx}, (long){valExpr});",
            SpecialType.System_UInt64
                => $"target.BindInt64({idx}, unchecked((long){valExpr}));",
            SpecialType.System_Double or SpecialType.System_Single or SpecialType.System_Decimal
                => $"target.BindDouble({idx}, (double){valExpr});",
            SpecialType.System_String
                => $"target.BindString({idx}, {valExpr});",
            SpecialType.System_DateTime
                => $"target.BindDateTime({idx}, {valExpr});",
            _ when u.ToDisplayString() == "System.TimeSpan"
                => $"target.BindTimeSpan({idx}, {valExpr});",
            _ when u.ToDisplayString() == "System.DateTimeOffset"
                => $"target.BindInt64({idx}, {valExpr}.UtcTicks);",
            _ => null,
        };

        if (col.IsNullableValueType)
        {
            var vName = $"v_{varPrefix}_{slot}";
            var body = directCall(vName);
            return body != null
                ? $"if ({access} is {{ }} {vName}) {{ {body} }} else target.BindNull({idx});"
                : $"target.BindValue({idx}, {access});";
        }
        return directCall(access) ?? $"target.BindValue({idx}, {access});";
    }

    /// <summary>Typed read from <c>SQLiteRow</c> (no boxing for primitives, strings, blobs and dates).</summary>
    private static string GenerateRowReadExpression(ColumnInfo col)
    {
        var underlying = GetUnderlyingType(col.UnderlyingType);
        var typeName = underlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        switch (underlying.SpecialType)
        {
            case SpecialType.System_String: return "row.GetString(ordinal)!";
            case SpecialType.System_Int32: return "row.GetInt32(ordinal)";
            case SpecialType.System_Int64: return "row.GetInt64(ordinal)";
            case SpecialType.System_Double: return "row.GetDouble(ordinal)";
            case SpecialType.System_Boolean: return "row.GetInt32(ordinal) == 1";
            case SpecialType.System_Single: return "(float)row.GetDouble(ordinal)";
            case SpecialType.System_Decimal: return "(decimal)row.GetDouble(ordinal)";
            case SpecialType.System_Byte: return "(byte)row.GetInt32(ordinal)";
            case SpecialType.System_SByte: return "(sbyte)row.GetInt32(ordinal)";
            case SpecialType.System_Int16: return "(short)row.GetInt32(ordinal)";
            case SpecialType.System_UInt16: return "(ushort)row.GetInt32(ordinal)";
            case SpecialType.System_UInt32: return "(uint)row.GetInt64(ordinal)";
            case SpecialType.System_UInt64: return "(ulong)row.GetInt64(ordinal)";
            case SpecialType.System_DateTime: return "row.GetDateTime(ordinal)";
        }
        if (underlying is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte })
            return "row.GetBytes(ordinal)!";
        // Enums, Guid, TimeSpan, DateTimeOffset, Uri, ...: the connection's standard conversion rules.
        return $"row.Get<{typeName}>(ordinal)";
    }

    private static List<IndexGroup> GetIndexGroups(ColumnInfo[] columns)
    {
        var groups = new Dictionary<string, IndexGroup>();

        foreach (var col in columns)
        {
            foreach (var idx in col.Indices)
            {
                var name = idx.Name ?? $"{col.Name}";
                if (!groups.TryGetValue(name, out var group))
                {
                    group = new IndexGroup { Name = name, Unique = idx.Unique, Columns = [] };
                    groups[name] = group;
                }
                else if (group.Unique != idx.Unique)
                {
                    throw new InvalidOperationException($"All columns in index '{name}' must have the same Unique value");
                }
                group.Columns.Add(col);
            }
        }

        return groups.Values.OrderBy(g => g.Name).ToList();
    }

    private sealed class EntityInfo
    {
        public required INamedTypeSymbol Symbol { get; init; }
        public required ClassDeclarationSyntax ClassDeclaration { get; init; }
        public required CreateFlags CreateFlags { get; init; }
        public required string Namespace { get; init; }
        public required string TypeName { get; init; }
        public required string FullTypeName { get; init; }
        public required bool IsGeneric { get; init; }
    }

    private sealed class MemberInfo
    {
        public required string Name { get; init; }
        public required ITypeSymbol Type { get; init; }
        public required bool IsProperty { get; init; }
        public required ISymbol Symbol { get; init; }
    }

    private sealed class ColumnInfo
    {
        public required string Name { get; init; }
        public required string PropertyName { get; init; }
        public required string ClrTypeName { get; init; }
        public required string FieldName { get; init; }
        public required string ConstructorCall { get; init; }
        public required string GetSqlDeclCall { get; init; }
        public required bool IsPK { get; init; }
        public required bool IsAutoInc { get; init; }
        public required bool IsAutoGuid { get; init; }
        public required IndexInfo[] Indices { get; init; }
        public required bool IsNullable { get; init; }
        public required int? MaxStringLength { get; init; }
        public required bool StoreAsText { get; init; }
        public required ITypeSymbol UnderlyingType { get; init; }
        public required bool IsNullableValueType { get; init; }
    }

    private sealed class IndexInfo
    {
        public string? Name { get; init; }
        public bool Unique { get; init; }
        public int Order { get; init; }
    }

    private sealed class IndexGroup
    {
        public required string Name { get; init; }
        public required bool Unique { get; init; }
        public required List<ColumnInfo> Columns { get; init; }
    }

    // CreateFlags enum values for reference in generator
    [Flags]
    private enum CreateFlags
    {
        None = 0,
        ImplicitPK = 1,
        ImplicitIndex = 2,
        AutoIncPK = 4,
        FullTextSearch3 = 8,
        FullTextSearch4 = 16,
        FullTextSearch5 = 32,
    }
}