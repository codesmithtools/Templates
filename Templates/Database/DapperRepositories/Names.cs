// What the templates share: the C# names of tables and columns, and their SQL names, quoted for the database.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CodeSmith.Engine;
using SchemaExplorer;

public static class Names
{
    // C#'s keywords: a parameter with one's name gets an @
    private static readonly HashSet<string> Keywords = new HashSet<string>
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
        "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
        "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
        "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof",
        "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong",
        "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    };

    // ---------------------------------------------------------------- C#

    /// <summary>The tables that get a record and a repository: all but temporal tables' history tables, which the
    /// database writes.</summary>
    public static List<TableSchema> Tables(DatabaseSchema database) =>
        database.Tables.Cast<TableSchema>().Where(t => !Flag(t, "CS_IsHistoryTable")).ToList();

    /// <summary>The record's name: the table's in Pascal case, singular (Orders: Order); with its owner's in front when
    /// another owner has a table that would have the same name; with Entity after it when it's the name of a type the
    /// generated code uses (Task: TaskEntity, Guid: GuidEntity); and with a number when another table has that name all
    /// the same (Foo_Bar next to FooBar: FooBar2). No two differ only in case: their files would be one on
    /// Windows.</summary>
    public static string Entity(TableSchema table) => NamesOf(table).Entity;

    /// <summary>The repository's name: OrderRepository (Task: TaskRepository).</summary>
    public static string Repository(TableSchema table) => NamesOf(table).Repository;

    private static (string Entity, string Repository) NamesOf(TableSchema table) => TableNames.GetValue(table.Database.Tables, Allocate)[(table.Owner, table.Name)];

    // The names of a database's tables, each once: worked out together, once for a database (a name depends on the other
    // tables': asking them each time took minutes for 600 tables). A schema read again is a new collection.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TableSchemaCollection, Dictionary<(string, string), (string Entity, string Repository)>> TableNames =
        new System.Runtime.CompilerServices.ConditionalWeakTable<TableSchemaCollection, Dictionary<(string, string), (string Entity, string Repository)>>();

    private static Dictionary<(string, string), (string Entity, string Repository)> Allocate(TableSchemaCollection tables)
    {
        // each table's name before Entity or a number goes after it: with its owner's where another owner has it too (by
        // the tables themselves: two whose names differ only in case are equal, and PostgreSQL has them)
        IEqualityComparer<TableSchema> itself = ReferenceEqualityComparer.Instance;
        var bare = tables.Cast<TableSchema>().ToDictionary(t => t, t => Identifier(StringUtil.ToSingular(StringUtil.ToPascalCase(t.Name))), itself);
        var shared = new HashSet<string>(bare.GroupBy(b => b.Value, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(b => b.Key.Owner).Distinct().Count() > 1).Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
        var names = bare.ToDictionary(b => b.Key, b => shared.Contains(b.Value) ? Identifier(StringUtil.ToPascalCase(b.Key.Owner)) + b.Value : b.Value, itself);
        string Unique(HashSet<string> used, string name)
        {
            string unique = name;
            for (int i = 2; !used.Add(unique); i++)
                unique = name + i;
            return unique;
        }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entity = new Dictionary<TableSchema, string>(itself);
        // of two tables with one name, the one called that keeps it (FooBar, not Foo_Bar); then by their names, so that the
        // same database always gives the same ones
        var ordered = names.Keys.OrderBy(t => names[t] == bare[t] && !Taken(names[t]) ? 0 : 1)
            .ThenBy(t => t.Name == names[t] ? 0 : string.Equals(t.Name, names[t], StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(t => t.Owner, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal).ToList();
        foreach (var table in ordered)
            entity[table] = Unique(used, Taken(names[table]) ? names[table] + "Entity" : names[table]);
        return ordered.ToDictionary(t => (t.Owner, t.Name),
            t => (entity[t], Unique(used, (Taken(names[t]) && entity[t] == names[t] + "Entity" ? names[t] : entity[t]) + "Repository")));
    }

    // The types a record's name mustn't be: in its own namespace it would hide one the generated code uses there
    // (Task: async Task), and elsewhere it would be ambiguous with one a file imports (Guid, with ImplicitUsings).
    // Those of the namespaces every generated project imports (System, System.IO, System.Linq, System.Threading.Tasks,
    // ...), found by name, and the libraries' the generated code uses (Dapper, ADO.NET, Bogus, xUnit) or imports.
    private static readonly string[] Imports = { "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks" };
    private static readonly string[] Assemblies = { "System.Private.CoreLib", "System.Runtime", "System.Collections", "System.Console", "System.Linq", "System.Net.Http", "System.Threading" };
    private static readonly HashSet<string> Libraries = new HashSet<string>
    {
        "CommandDefinition", "DbString", "DynamicParameters", "SqlMapper",
        "DbCommand", "DbConnection", "DbDataReader", "DbException", "DbParameter", "DbTransaction", "Constraint", "Rule",
        "Binder", "Chars", "Database", "Faker", "Hashids", "Person", "Randomizer", "Tokenizer", "Transliterater", "Trie", "Utils",
        "Assert", "Fact", "Record", "Theory",
    };
    private static readonly Dictionary<string, bool> Seen = new Dictionary<string, bool>();

    private static bool Taken(string name)
    {
        lock (Seen)
        {
            if (!Seen.TryGetValue(name, out bool taken))
                Seen[name] = taken = Libraries.Contains(name) || Imports.Any(n => new[] { "", "`1", "`2", "`3" }.Any(arity =>
                    Assemblies.Any(assembly => Type.GetType(n + "." + name + arity + ", " + assembly, false) is { IsPublic: true })));
            return taken;
        }
    }

    // What a record has already: a column of one's name (Equals) gets Value after it, as one of the record's own name
    // does (a second Equals is CS0102)
    private static readonly string[] Inherited =
        { "Equals", "GetHashCode", "GetType", "ToString", "Finalize", "MemberwiseClone", "Clone", "EqualityContract", "PrintMembers", "Deconstruct" };

    /// <summary>A column's property: its name in Pascal case (order_id: OrderId), not the record's own name nor one it
    /// has already (Equals: EqualsValue), and once.</summary>
    public static string Property(ColumnSchema column) => PropertyNames.GetValue(column.Table.Columns, columns =>
    {
        var names = new Dictionary<string, string>();
        var taken = new HashSet<string>(Inherited) { Entity(column.Table) };
        foreach (ColumnSchema c in columns)
        {
            string name = Identifier(StringUtil.ToPascalCase(c.Name));
            if (taken.Contains(name))
                name += "Value";
            for (int i = 2; taken.Contains(name); i++)
                name = Identifier(StringUtil.ToPascalCase(c.Name)) + i;
            taken.Add(name);
            names[c.Name] = name;
        }
        return names;
    })[column.Name];

    // A table's properties' names, worked out once
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ColumnSchemaCollection, Dictionary<string, string>> PropertyNames =
        new System.Runtime.CompilerServices.ConditionalWeakTable<ColumnSchemaCollection, Dictionary<string, string>>();

    /// <summary>A method parameter: the name in camel case (OrderId: orderId, LineItem: lineItem), @class for a
    /// keyword, and not a name the repository's methods use themselves.</summary>
    public static string Parameter(string name)
    {
        string camel = Identifier(StringUtil.ToCamelCase(name));
        if (camel == "connection" || camel == "cancellationToken" || camel == "sql")
            return camel + "Value";
        return Keywords.Contains(camel) ? "@" + camel : camel;
    }

    /// <summary>"required " for a column a new record must set: one that can't be null and that the database doesn't
    /// write itself.</summary>
    public static string Required(ColumnSchema column) => !column.AllowDBNull && Written(column) ? "required " : "";

    /// <summary>What a property that isn't required starts with, where null would be a warning: the text or bytes of a
    /// column the database writes (a rowversion).</summary>
    public static string Initial(ColumnSchema column) =>
        !column.AllowDBNull && !Written(column) && column.GetClrType(TypeMapping.Modern) is { IsValueType: false } ? " = null!;" : "";

    // ---------------------------------------------------------------- SQL

    /// <summary>The database's provider, by name: for SQL scripts (DdlSchemaProvider), the provider of the scripts'
    /// dialect (CS_Dialect), so the SQL fits the database the scripts make.</summary>
    public static string ProviderName(DatabaseSchema database)
    {
        string name = database.Provider?.Name ?? "";
        if (name != "DdlSchemaProvider")
            return name;
        return System.Convert.ToString(database.ExtendedProperties["CS_Dialect"]?.Value) switch
        {
            "SqlServer" => "SqlSchemaProvider",
            "PostgreSQL" => "PostgreSQLSchemaProvider",
            "MySQL" => "MySQLSchemaProvider",
            "SQLite" => "SQLiteSchemaProvider",
            _ => name,
        };
    }

    /// <summary>An identifier quoted for the database: [x] (SQL Server), "x" (PostgreSQL, SQLite), `x`
    /// (MySQL).</summary>
    public static string Quote(DatabaseSchema database, string name)
    {
        switch (ProviderName(database))
        {
            case "SqlSchemaProvider":
                return "[" + name.Replace("]", "]]") + "]";
            case "MySQLSchemaProvider":
                return "`" + name.Replace("`", "``") + "`";
            case "PostgreSQLSchemaProvider":
            case "SQLiteSchemaProvider":
                return "\"" + name.Replace("\"", "\"\"") + "\"";
            default:
                throw new NotSupportedException(ProviderName(database) +
                    ": the templates write SQL for SQL Server, PostgreSQL, MySQL and SQLite.");
        }
    }

    /// <summary>The table's SQL name, with its schema unless that's the database's own default (SQL Server's dbo,
    /// PostgreSQL's public): main on SQL Server and dbo on PostgreSQL are schemas like any other. The default is said too
    /// when another schema has something the database can take for that name (a view, a synonym): which one a bare name means depends on who's connected.</summary>
    public static string Table(TableSchema table)
    {
        string name = Quote(table.Database, table.Name);
        bool bare = string.IsNullOrEmpty(table.Owner) || table.Owner == DefaultSchema(table.Database) && !InSeveralSchemas(table);
        return bare ? name : Quote(table.Database, table.Owner) + "." + name;
    }

    private static string DefaultSchema(DatabaseSchema database) => ProviderName(database) switch
    {
        "SqlSchemaProvider" => "dbo",
        "PostgreSQLSchemaProvider" => "public",
        "SQLiteSchemaProvider" => "main",
        "MySQLSchemaProvider" => database.Name,
        _ => null,
    };

    private static bool InSeveralSchemas(TableSchema table) => table.ExtendedProperties.Contains("CS_AlsoNamedIn") ||
        SharedNames.GetValue(table.Database.Tables, tables => new HashSet<string>(
        tables.Cast<SchemaObjectWithOwnerBase>().Concat(table.Database.Views.Cast<SchemaObjectWithOwnerBase>())
            .GroupBy(t => t.Name, SameName)
            .Where(g => g.Select(t => t.Owner).Distinct().Count() > 1).Select(g => g.Key), SameName)).Contains(table.Name);

    // A database can take Cafe and Café, or half and full width, for one name (its collation): any that may be are.
    private static readonly StringComparer SameName = StringComparer.Create(CultureInfo.InvariantCulture,
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TableSchemaCollection, HashSet<string>> SharedNames =
        new System.Runtime.CompilerServices.ConditionalWeakTable<TableSchemaCollection, HashSet<string>>();

    /// <summary>A column's SQL name.</summary>
    public static string Column(ColumnSchema column) => Quote(column.Table.Database, column.Name);

    /// <summary>A column in a SELECT, aliased to its property where the names differ ("order_id" AS "OrderId"; not
    /// just in case, which Dapper ignores).</summary>
    public static string Selected(ColumnSchema column) =>
        string.Equals(column.Name, Property(column), StringComparison.OrdinalIgnoreCase)
            ? Column(column)
            : Column(column) + " AS " + Quote(column.Table.Database, Property(column));

    /// <summary>"x" = @X: the column, and the parameter Dapper fills from its property.</summary>
    public static string Assignment(ColumnSchema column) => Column(column) + " = " + Value(column);

    /// <summary>@X, the parameter Dapper fills from a column's property. PostgreSQL takes a string for jsonb, xml or an
    /// enum only as one: @X::jsonb.</summary>
    public static string Value(ColumnSchema column) => "@" + Property(column) + Cast(column);

    // the text types a string goes into as it is
    private static readonly HashSet<string> TextTypes = new HashSet<string>
        { "text", "varchar", "character varying", "bpchar", "char", "character", "name", "citext" };

    /// <summary>Whether a string column, or an array of strings, is of a type of text (not PostgreSQL's jsonb or an
    /// enum).</summary>
    public static bool IsText(ColumnSchema column) => TextTypes.Contains(column.NativeType.EndsWith("[]") ? column.NativeType.Substring(0, column.NativeType.Length - 2) : column.NativeType);

    private static string Cast(ColumnSchema column)
    {
        if (ProviderName(column.Table.Database) != "PostgreSQLSchemaProvider")
            return "";
        string type = column.NativeType;
        string element = type.EndsWith("[]") ? type.Substring(0, type.Length - 2) : type;
        var clr = column.GetClrType(TypeMapping.Modern);
        if (clr != typeof(string) && clr != typeof(string[]) || IsText(column))
            return "";
        return "::" + (System.Text.RegularExpressions.Regex.IsMatch(element, "^[a-z_][a-z0-9_ ]*$") ? element : Quote(column.Table.Database, element)) + type.Substring(element.Length);
    }

    /// <summary>Whether the database numbers the column itself (an identity, serial, auto_increment or SQLite's
    /// INTEGER PRIMARY KEY AUTOINCREMENT): CS_IsIdentity, which a provider may not give.</summary>
    public static bool IsIdentity(ColumnSchema column) => Flag(column, "CS_IsIdentity");

    /// <summary>Whether an INSERT or UPDATE writes the column: not one the database writes (an identity, a computed
    /// column, a temporal table's period, a SQL Server rowversion).</summary>
    public static bool Written(ColumnSchema column) =>
        !IsIdentity(column) && !Flag(column, "CS_IsComputed") && !Flag(column, "CS_IsGeneratedAlways") &&
        !((column.NativeType == "timestamp" || column.NativeType == "rowversion") &&
          column.GetClrType(TypeMapping.Modern) == typeof(byte[]));

    // A true/false extended property; false where the provider doesn't give it.
    private static bool Flag(SchemaObjectBase item, string name) =>
        bool.TryParse(Convert.ToString(item.ExtendedProperties[name]?.Value), out bool value) && value;

    /// <summary>The table's key columns, in the table's column order (none without a primary key): a provider may give
    /// them in another (the PostgreSQL providers give them by name), and they're the order of a method's parameters.</summary>
    public static List<ColumnSchema> Key(TableSchema table) =>
        table.HasPrimaryKey
            ? table.PrimaryKey.MemberColumns.Cast<MemberColumnSchema>().Select(c => table.Columns[c.Name]).OrderBy(c => table.Columns.IndexOf(c)).ToList()
            : new List<ColumnSchema>();

    /// <summary>The key column the database numbers, which an insert returns: a one-column primary key that's an
    /// identity; else null.</summary>
    public static ColumnSchema GeneratedKey(TableSchema table)
    {
        var key = Key(table);
        return key.Count == 1 && IsIdentity(key[0]) ? key[0] : null;
    }

    /// <summary>What follows an INSERT's VALUES (...) to return the key the database numbered: RETURNING, or a second
    /// statement that reads it.</summary>
    public static string NewKey(ColumnSchema key)
    {
        string indent = new string(' ', 12);
        switch (ProviderName(key.Table.Database))
        {
            case "SqlSchemaProvider":
                return ";" + Environment.NewLine + indent + "SELECT SCOPE_IDENTITY();";
            case "MySQLSchemaProvider":
                return ";" + Environment.NewLine + indent + "SELECT LAST_INSERT_ID();";
            default: // PostgreSQL, SQLite (3.35 and later)
                return Environment.NewLine + indent + "RETURNING " + Column(key);
        }
    }

    /// <summary>A line of SQL: <paramref name="start"/>, the items joined with ", ", and <paramref name="end"/>,
    /// wrapped before an item that would pass column 120. The SQL is indented 12 spaces (a raw string literal in a
    /// method), and a line that wraps goes on at 16.</summary>
    public static string Clause(string start, IEnumerable<string> items, string end = "")
    {
        var text = new System.Text.StringBuilder(start);
        int width = 12 + start.Length;
        bool first = true;
        foreach (string item in items)
        {
            if (!first)
            {
                text.Append(',');
                width++;
                if (width + 1 + item.Length > 120)
                {
                    text.Append(Environment.NewLine).Append(' ', 16);
                    width = 16;
                }
                else
                {
                    text.Append(' ');
                    width++;
                }
            }
            first = false;
            text.Append(item);
            width += item.Length;
        }
        return text.Append(end).ToString();
    }

    // A C# identifier: a name that starts with a digit gets an underscore; other characters go.
    private static string Identifier(string name)
    {
        var chars = (name ?? "").Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray();
        string identifier = new string(chars);
        return identifier.Length == 0 ? "_" : char.IsDigit(identifier[0]) ? "_" + identifier : identifier;
    }
}
