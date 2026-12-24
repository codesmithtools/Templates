// What the API, client and UI templates share: routes, key parameters, request shapes, lists (their sorts, searches and
// filters), JSON names and TypeScript types. Names.cs (the entities' templates') names the C# side.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CodeSmith.Engine;
using SchemaExplorer;

public static class Web
{
    private static readonly HashSet<string> Keywords = new HashSet<string>
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while",
        // and TypeScript's, which the client's parameters can't be either (a module is strict: eval, arguments)
        "delete", "export", "extends", "function", "import", "let", "super", "var", "with", "yield", "await", "debugger",
        "instanceof", "implements", "package", "eval", "arguments",
    };

    // what a key's parameters are beside: the endpoints' other parameters and locals (db, request, environment,
    // cancellationToken, entity, problem), and the client's (request, row, and what its calls call: call, found, encodeURIComponent, undefined)
    private static readonly HashSet<string> KeyNeighbours = new HashSet<string>
    {
        "db", "request", "environment", "cancellationToken", "entity", "problem", "routes", "group", "e",
        "row", "call", "found", "query", "paged", "options", "list", "z", "undefined", "encodeURIComponent",
    };

    /// <summary>A table's endpoints: its DbSet's name in kebab case (LineItems: /api/line-items).</summary>
    public static string Route(TableSchema table) =>
        "/api/" + Regex.Replace(Names.Set(table), "(?<=[a-z0-9])([A-Z])|(?<=[A-Z])([A-Z])(?=[a-z])", "-$1$2").ToLowerInvariant();

    /// <summary>The columns a row is found by: its primary key's, in the key's order (none without one, nor with one an
    /// address can't have: Unaddressable).</summary>
    public static List<ColumnSchema> Key(TableSchema table) =>
        table.HasPrimaryKey && Unaddressable(table) == null ? KeyColumns(table) : new List<ColumnSchema>();

    private static List<ColumnSchema> KeyColumns(TableSchema table) => Names.KeyColumns(table).Select(c => table.Columns[c.Name]).ToList();

    /// <summary>The first column of a table's key that a row's address can't have, so its rows are only listed: a list
    /// (PostgreSQL's int[]), or one of a type EF Core can't have in a key (Names.Unkeyable) or the API doesn't know (inet, a
    /// range); null where there's none.</summary>
    public static ColumnSchema Unaddressable(TableSchema table) =>
        table.HasPrimaryKey ? Names.Unkeyable(table) ?? KeyColumns(table).FirstOrDefault(c => IsArray(c) || Unknown(c)) : null;

    /// <summary>A key column's parameter, in C# and TypeScript: its property in camel case (OrderId: orderId), with
    /// Value after it where it's a keyword or a name the code around it has (class: classValue, db: dbValue), and a
    /// number where another column's has it.</summary>
    public static string Parameter(ColumnSchema column) => ParameterNames(column.Table).Parameters[column];

    // A property in camel case, as the parameters have it (not JSON's: OrderID is orderID).
    private static string Camel(ColumnSchema column)
    {
        string name = Names.Property(column);
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    // The table's columns' parameters (Parameter) and filters (Filter), each once in the table; worked out once a table
    // (a schema read again is new tables).
    private static (Dictionary<ColumnSchema, string> Parameters, Dictionary<ColumnSchema, string> Filters) ParameterNames(TableSchema table) =>
        TableParameters.GetValue(table, ParameterNamesOf).Names;

    private sealed class TableNames
    {
        public (Dictionary<ColumnSchema, string>, Dictionary<ColumnSchema, string>) Names;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TableSchema, TableNames> TableParameters =
        new System.Runtime.CompilerServices.ConditionalWeakTable<TableSchema, TableNames>();

    private static TableNames ParameterNamesOf(TableSchema table)
    {
        var parameters = new Dictionary<ColumnSchema, string>();
        var filters = new Dictionary<ColumnSchema, string>();
        var parameterNames = new HashSet<string>();
        var filterNames = new HashSet<string>(ListParameters);
        string Once(string name, HashSet<string> taken)
        {
            string unique = name;
            for (int i = 2; !taken.Add(unique); i++)
                unique = name + i;
            return unique;
        }
        foreach (ColumnSchema column in table.Columns)
        {
            string name = Camel(column);
            parameters[column] = Once(Keywords.Contains(name) || KeyNeighbours.Contains(name) ? name + "Value" : name, parameterNames);
            filters[column] = Once(ListParameters.Contains(name) ? name + "Filter" : Keywords.Contains(name) ? name + "Value" : name, filterNames);
        }
        return new TableNames { Names = (parameters, filters) };
    }

    // ---- the records' and their members' names ----

    // FullStack's own names in a table's records (the response's From, the requests' ToEntity and ApplyTo, the records
    // themselves): a column's property can't be one of its record's members, nor its record's name, so where one has
    // it, the record's name or member gives way (From: FromEntity), as a navigation does; a number after that. A
    // record's name gives way to a table's entity too (a table named ProductResponse: Product's is ProductResponseRecord).
    private static string Own(TableSchema table, params string[] names) => Own(table, false, names);

    private static string Own(TableSchema table, bool type, params string[] names)
    {
        var taken = new HashSet<string>(Names.Columns(table).Select(Names.Property));
        if (type)
            taken.UnionWith(Entities(table.Database));
        foreach (string name in names)
            if (!taken.Contains(name))
                return name;
        string last = names[names.Length - 1];
        for (int i = 2; ; i++)
            if (!taken.Contains(last + i))
                return last + i;
    }

    /// <summary>The record a row is returned as: ProductResponse (ProductResponseRecord where a column or a table's
    /// entity has that name).</summary>
    public static string Response(TableSchema table) => Own(table, true, Names.Entity(table) + "Response", Names.Entity(table) + "ResponseRecord");

    /// <summary>The record a new row is sent as: CreateProductRequest (or ...Record).</summary>
    public static string CreateRequest(TableSchema table) => Own(table, true, "Create" + Names.Entity(table) + "Request", "Create" + Names.Entity(table) + "RequestRecord");

    /// <summary>The record a row's changes are sent as: UpdateProductRequest (or ...Record).</summary>
    public static string UpdateRequest(TableSchema table) => Own(table, true, "Update" + Names.Entity(table) + "Request", "Update" + Names.Entity(table) + "RequestRecord");

    // The names of the database's tables' entities, worked out once (a schema read again is new tables).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TableSchemaCollection, HashSet<string>> EntityNames =
        new System.Runtime.CompilerServices.ConditionalWeakTable<TableSchemaCollection, HashSet<string>>();

    /// <summary>Every table's entity's name.</summary>
    public static HashSet<string> Entities(DatabaseSchema database) =>
        EntityNames.GetValue(database.Tables, tables => new HashSet<string>(tables.Cast<TableSchema>().Select(Names.Entity), StringComparer.Ordinal));

    /// <summary>A type the API or the client has of its own (SaveProblem, Problem, RowCount): Record after it where a
    /// table's entity has its name, so the entity's is never hidden.</summary>
    public static string Own(DatabaseSchema database, string name) => Entities(database).Contains(name) ? name + "Record" : name;

    /// <summary>A type of TypeScript's own that the client uses (Promise): globalThis.Promise where a table's entity has
    /// its name, which would hide it.</summary>
    public static string Global(DatabaseSchema database, string name) => Entities(database).Contains(name) ? "globalThis." + name : name;

    /// <summary>What a table's entity is named like, of the types FullStack generates, and what that type is named
    /// instead (a warning each): another table's records, the API's and the client's own types.</summary>
    public static List<string> Clashes(TableSchema table, string apiName)
    {
        string entity = Names.Entity(table);
        var clashes = new List<string>();
        void Clash(string what, string instead) =>
            clashes.Add(table.FullName + "'s entity is " + entity + ", the name of " + what + ", so that one is " + instead + ".");
        foreach (TableSchema other in table.Database.Tables)
        {
            string name = Names.Entity(other);
            if (other == table)
                continue;
            if (name + "Configuration" == entity)
                Clash(other.FullName + "'s EF Core configuration", Names.Configuration(other));
            if (name + "Response" == entity)
                Clash(other.FullName + "'s response record", Response(other));
            if ("Create" + name + "Request" == entity)
                Clash(other.FullName + "'s create request", CreateRequest(other));
            if ("Update" + name + "Request" == entity)
                Clash(other.FullName + "'s update request", UpdateRequest(other));
            foreach (string helper in new[] { "Sort", "Filter", "ListOptions" })
                if (name + helper == entity)
                    Clash("the client's " + name + helper + " type", Own(table.Database, name + helper));
        }
        foreach (string own in new[] { "SaveProblem", "SaveRefusal", apiName + "RowCount" })
            if (own == entity)
                Clash("the API's own " + own, Own(table.Database, own));
        foreach (string own in new[] { "Paged", "ListOptions", "RowCount", "Problem", "ApiError", apiName + "Client", apiName + "ClientOptions" })
            if (own == entity)
                Clash("the client's own " + own, Own(table.Database, own));
        if (ClientProperty(table) == "rowCountRecords" && entity == "RowCount")
            clashes.Add(table.FullName + "'s calls in the client are rowCountRecords: its rowCounts counts every table's rows.");
        return clashes;
    }

    // the .NET types the API and the client know: text, numbers, bools, dates and times, GUIDs and bytes
    private static readonly HashSet<string> Known = new HashSet<string>
    {
        "string", "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double", "decimal",
        "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan", "Guid", "byte[]", "char", IPAddress, PhysicalAddress,
    };

    // PostgreSQL's inet, and its macaddr and macaddr8, which the API writes and reads as text (Requests.cst's converters)
    private const string IPAddress = "System.Net.IPAddress", PhysicalAddress = "System.Net.NetworkInformation.PhysicalAddress";

    private static bool AnyOf(DatabaseSchema database, string exclude, params string[] types) => Tables(database, exclude).SelectMany(Names.Columns)
        .Any(c => types.Contains(IsArray(c) ? Element(c) : Names.Type(c).TrimEnd('?')));

    /// <summary>Whether a table of the app's has an IP address, or a MAC address.</summary>
    public static bool IPAddresses(DatabaseSchema database, string exclude) => AnyOf(database, exclude, IPAddress);

    public static bool PhysicalAddresses(DatabaseSchema database, string exclude) => AnyOf(database, exclude, PhysicalAddress);

    /// <summary>Whether a table of the app's has a floating-point number that may be NaN or infinite, which JSON has as text
    /// ("NaN"): SQL Server's and MySQL's can't be.</summary>
    public static bool NotFinite(DatabaseSchema database, string exclude) =>
        Provider(database) is not ("SqlSchemaProvider" or "MySQLSchemaProvider") && AnyOf(database, exclude, "double", "float");

    /// <summary>Whether the API and the UI take a column as text without knowing it is: its .NET type isn't one they know,
    /// nor an array of one.</summary>
    public static bool Unknown(ColumnSchema column) =>
        Names.Mapped(column) && BitString(column) == null && !Known.Contains(IsArray(column) ? Element(column) : Names.Type(column).TrimEnd('?'));

    // ---- tables left out ----

    /// <summary>Whether a table is left out (Exclude: sysdiagrams, __EFMigrationsHistory, aspnet_*): Names.Excluded, as
    /// the entities have it.</summary>
    public static bool Excluded(TableSchema table, string patterns) => Names.Excluded(table, patterns);

    /// <summary>The tables the app has: all but those left out.</summary>
    public static List<TableSchema> Tables(DatabaseSchema database, string exclude) => Names.Tables(database, exclude);

    /// <summary>Whether a foreign key is between two of the app's tables, with keys (one EF Core can't map too: Names.Unrelated).</summary>
    public static bool Related(TableKeySchema key, string exclude) =>
        Names.HasKey(key.ForeignKeyTable) && Names.HasKey(key.PrimaryKeyTable) && !Excluded(key.ForeignKeyTable, exclude) && !Excluded(key.PrimaryKeyTable, exclude);

    /// <summary>The app's tables' foreign keys that refer to a table.</summary>
    public static List<TableKeySchema> ReferencesTo(TableSchema table, string exclude) =>
        Names.ReferencesTo(table, exclude).Concat(table.Database.Tables.Cast<TableSchema>().SelectMany(t => t.ForeignKeys.Cast<TableKeySchema>())
            .Where(k => k.PrimaryKeyTable.FullName == table.FullName && Related(k, exclude) && !Names.Related(k, exclude))).ToList();

    /// <summary>The response's factory from an entity: From (FromEntity where a column is named From).</summary>
    public static string From(TableSchema table) => Own(table, "From", "FromEntity");

    /// <summary>The new row's request's entity: ToEntity (CreateEntity where a column is named ToEntity).</summary>
    public static string ToEntity(TableSchema table) => Own(table, "ToEntity", "CreateEntity");

    /// <summary>What applies the changes to an entity: ApplyTo (ApplyToEntity where a column is named ApplyTo).</summary>
    public static string ApplyTo(TableSchema table) => Own(table, "ApplyTo", "ApplyToEntity");

    /// <summary>The key's route template: "{orderId}/{lineNum}". Text is encoded in an address, its / too (a%2Fb): the
    /// API reads it from the address as it was sent (Requests.cst).</summary>
    public static string KeyRoute(TableSchema table) => string.Join("/", Key(table).Select(c => "{" + Parameter(c) + "}"));

    /// <summary>The C# type of a key's or a filter's parameter: the column's, but for bytes and bit strings the API's own
    /// type that reads their text (ASP.NET Core takes an array from the body, and a bit string's text for a number).</summary>
    public static string ParameterType(ColumnSchema column) =>
        IsBytes(column) ? Own(column.Table.Database, "KeyBytes") : BitString(column) != null ? Own(column.Table.Database, "KeyBits") : Names.Type(column).TrimEnd('?');

    /// <summary>The entity's value of a key's parameter (hash: hash.Bytes).</summary>
    public static string ParameterValue(ColumnSchema column) =>
        Parameter(column) + (IsBytes(column) ? ".Bytes" : BitString(column) != null ? ".Number" : "");

    /// <summary>The entity's values of a filter's parameter.</summary>
    public static string FilterValues(ColumnSchema column) =>
        IsBytes(column) ? ParameterType(column) + ".BytesOf(" + Filter(column) + ")" : BitString(column) != null ? ParameterType(column) + ".NumbersOf(" + Filter(column) + ")"
            // an enum of PostgreSQL's: a parameter each, which has its type (a list's would be text)
            : Names.StoreTypeString(column) ? "EF.MultipleParameters(" + Filter(column) + ")" : Filter(column);

    private static bool IsBytes(ColumnSchema column) => Names.Type(column).TrimEnd('?') == "byte[]";

    /// <summary>A key's column in a row's address, in C# (the Location of a new row): as JSON has it, whatever the server's
    /// culture, and encoded.</summary>
    public static string Location(ColumnSchema column, string value, string api) =>
        Names.Type(column).TrimEnd('?') switch
        {
            "Guid" => "{" + value + "}",
            "string" => "{Uri.EscapeDataString(" + value + ")}",
            _ => "{" + api + ".Address(" + FromEntity(column, value, api) + ")}",
        };

    /// <summary>A key's column in a row's address, in TypeScript: encoded (bytes as base64url).</summary>
    public static string EncodeTs(ColumnSchema column) =>
        IsBytes(column) ? "${" + Parameter(column) + ".replace(/\\+/g, \"-\").replace(/\\//g, \"_\").replace(/=+$/, \"\")}" : "${encodeURIComponent(" + Parameter(column) + ")}";

    /// <summary>A column's JSON name, as ASP.NET Core writes it (System.Text.Json's camel case: AccountID is accountID).</summary>
    public static string Json(ColumnSchema column) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(Names.Property(column));

    /// <summary>A column the database fills in itself (an identity, SQLite's INTEGER PRIMARY KEY, a rowversion, a computed
    /// column).</summary>
    public static bool Generated(ColumnSchema column) =>
        Names.IsRowVersion(column) || Names.IsComputed(column) || column.IsPrimaryKeyMember && Names.HasDefault(column) ||
        bool.TryParse(Convert.ToString(column.ExtendedProperties["CS_IsIdentity"]?.Value), out bool identity) && identity;

    /// <summary>What a new row is given: every column the database doesn't fill in.</summary>
    public static List<ColumnSchema> Creates(TableSchema table) => Names.Columns(table).Where(c => !Generated(c)).ToList();

    /// <summary>What a change can set: the new row's columns but its key.</summary>
    public static List<ColumnSchema> Updates(TableSchema table) => Creates(table).Where(c => !c.IsPrimaryKeyMember).ToList();

    /// <summary>A column of a unique key another table refers to, which a row keeps once it has it (EF Core's alternate
    /// key): an update may send it, as it is.</summary>
    public static bool Fixed(ColumnSchema column, string exclude) => !column.IsPrimaryKeyMember && Names.AlternateKey(column, exclude);

    /// <summary>The table's rowversion, which an update sends back so that no one else's change is lost; null without
    /// one.</summary>
    public static ColumnSchema RowVersion(TableSchema table) => Names.Columns(table).FirstOrDefault(Names.IsRowVersion);

    /// <summary>Whether a request has to have a column: it can't be null, and (for a new row) the database has no default
    /// for it, or (for a change) it can be changed.</summary>
    public static bool Must(ColumnSchema column, bool create, string exclude) =>
        !column.AllowDBNull && (create ? !Optional(column) : !Fixed(column, exclude));

    /// <summary>Whether a text column has a limit the API and the form check (not text or ntext, whose size is the
    /// storage's, nor an enum, whose values say it).</summary>
    public static bool Limited(ColumnSchema column) =>
        Names.Type(column).TrimEnd('?') == "string" && column.Size > 0 && column.Size < 1_000_000 && !Blob(column) && EnumValues(column) == null;

    /// <summary>A request property's checks, as attributes (minimal APIs' validation: a 400 that names the field), each
    /// saying what the field, by its label, takes: that it's there, its length, a number's range and decimals, a date's
    /// range, an enum's values, a SET's, a bit string's 0s and 1s, JSON. A new row's column with a default may be left out
    /// (null).</summary>
    public static List<string> Checks(ColumnSchema column, string label, bool create, string exclude)
    {
        var checks = new List<string>();
        string type = Names.Type(column).TrimEnd('?');
        bool array = IsArray(column);
        void Check(string attribute, string arguments, string message) =>
            checks.Add("[" + attribute + "(" + (arguments.Length > 0 ? arguments + ", " : "") + "ErrorMessage = " + CsText(message.Replace("{", "{{").Replace("}", "}}")) + ")]");
        if (Must(column, create, exclude))
            Check("Required", type == "string" && !column.IsPrimaryKeyMember ? "AllowEmptyStrings = true" : "", label + (
                Number(type) ? " is required. Send 0 to set it to zero." : type == "bool" ? " is required: true or false." : " is required."));
        if (Limited(column))
            Check("MaxLength", column.Size.ToString(Invariant), label + " takes at most " + Count(column.Size, "character") + ".");
        else if (type == "byte[]" && column.Size > 0 && column.Size < 1_000_000 && Native(column) is "binary" or "varbinary" or "raw")
            Check("MaxLength", column.Size.ToString(Invariant), label + " takes at most " + Count(column.Size, "byte") + ".");
        // a key the database would fill up with zeros: the row's address wouldn't find it
        if (type == "byte[]" && column.IsPrimaryKeyMember && column.Size > 0 && Native(column) == "binary")
            Check("MinLength", column.Size.ToString(Invariant), label + " takes " + Count(column.Size, "byte") + ".");
        var limits = Limits(column);
        if (limits.Min != null)
            Check("Range", "typeof(" + type + "), \"" + limits.Min + "\", \"" + limits.Max + "\", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true",
                label + " takes " + (type == "decimal" ? "a number" : "a date") + " from " + limits.Min + " to " + limits.Max + ".");
        if (Exact(column))
            Check("DecimalPlaces", column.Scale.ToString(Invariant), label + (column.Scale == 0 ? " takes a whole number." : " takes at most " + Count(column.Scale, "decimal place") + "."));
        var values = EnumValues(column);
        string among = values == null ? "" : values.Count > 12 ? "one of its " + values.Count + " values" : "one of: " + string.Join(", ", values.Select(v => v == "" ? "(empty)" : v));
        if (values != null && array)
            checks.Add("[AllowedItems(" + string.Join(", ", values.Select(Cs)) + ")]");
        else if (values != null && IsSet(column))
            Check("RegularExpression", Cs("^(?:(?:" + Alternatives(values) + ")(?:,(?:" + Alternatives(values) + "))*)?$"), label + " takes some of its values, separated by commas: " + string.Join(", ", values) + ".");
        else if (values != null)
            checks.Add("[AllowedValues(" + string.Join(", ", values.Select(Cs)) + ", null" +
                ", ErrorMessage = " + CsText((label + " must be " + among + ".").Replace("{", "{{").Replace("}", "}}")) + ")]");
        if (BitString(column) != null)
            Check("RegularExpression", Cs(BitPattern(column)), label + " takes 0s and 1s" + (BitLength(column) == 0 ? "" : BitExact(column) ? ", " + BitLength(column) + " of them" : ", at most " + BitLength(column)) + ".");
        if (Native(column) is "json" or "jsonb" && type == "string")
            Check("Json", "", label + " takes JSON.");
        return checks;
    }

    private static readonly System.Globalization.CultureInfo Invariant = System.Globalization.CultureInfo.InvariantCulture;

    private static string Count(int number, string what) => number.ToString("N0", Invariant) + " " + what + (number == 1 ? "" : "s");

    private static bool Number(string type) =>
        type is "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong" or "float" or "double" or "decimal";

    /// <summary>Whether a column is a decimal with a precision and scale the database keeps to (numeric(10,2); SQL
    /// Server's money is (19,4)), which the API and the form check.</summary>
    public static bool Exact(ColumnSchema column) =>
        Names.Type(column).TrimEnd('?') == "decimal" && column.Precision > 0 && column.Precision <= 38 && column.Scale >= 0 && column.Scale <= column.Precision;

    // The least and the most a column takes, where its .NET type takes more: a decimal's, by its precision and scale, and
    // SQL Server's money, datetime (from 1753) and smalldatetime
    private static (string Min, string Max) Limits(ColumnSchema column)
    {
        string native = Native(column);
        bool sqlServer = Provider(column.Table.Database) == "SqlSchemaProvider";
        if (sqlServer && native == "money")
            return ("-922337203685477.5808", "922337203685477.5807");
        if (sqlServer && native == "smallmoney")
            return ("-214748.3648", "214748.3647");
        if (sqlServer && native == "datetime")
            return ("1753-01-01", "9999-12-31T23:59:59.997");
        if (sqlServer && native == "smalldatetime")
            return ("1900-01-01", "2079-06-06T23:59:00");
        if (!Exact(column) || column.Precision > 28) // more than a .NET decimal has
            return (null, null);
        string most = (column.Precision > column.Scale ? new string('9', column.Precision - column.Scale) : "0") + (column.Scale > 0 ? "." + new string('9', column.Scale) : "");
        return ("-" + most, most);
    }

    // A C# string literal in one line: "text", escaped
    private static string CsText(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";

    private static string Alternatives(IEnumerable<string> values) => string.Join("|", values.Select(Regex.Escape));

    /// <summary>A C# string literal: "text", escaped.</summary>
    public static string Cs(string text) => "@\"" + (text ?? "").Replace("\"", "\"\"") + "\"";

    // ---- columns whose JSON isn't their .NET type's: arrays, bit strings, enums ----

    /// <summary>Whether a column is an array (PostgreSQL's text[], int4[]): a list in JSON. Bytes (byte[]) aren't.</summary>
    public static bool IsArray(ColumnSchema column)
    {
        string type = Names.Type(column).TrimEnd('?');
        return type.EndsWith("[]") && type != "byte[]";
    }

    /// <summary>An array's element's C# type: string, int.</summary>
    public static string Element(ColumnSchema column)
    {
        string type = Names.Type(column).TrimEnd('?');
        return type.Substring(0, type.Length - 2).TrimEnd('?');
    }

    /// <summary>A bit string, which the API sends as text of 0s and 1s: "BitArray" for PostgreSQL's bit(n) and bit
    /// varying (as Npgsql reads them), "ulong" for MySQL's BIT(n) (n over 1: BIT(1) is a bool); null for any other
    /// column.</summary>
    public static string BitString(ColumnSchema column)
    {
        string type = Names.Type(column).TrimEnd('?');
        if (type is "System.Collections.BitArray" or "BitArray")
            return "BitArray";
        return type == "ulong" && Native(column) == "bit" ? "ulong" : null;
    }

    /// <summary>A bit string's most bits (bit(8): 8; 0 for a bit varying without a limit).</summary>
    public static int BitLength(ColumnSchema column)
    {
        if (column.Size > 0)
            return column.Size;
        var size = Regex.Match(Convert.ToString(column.ExtendedProperties["CS_ColumnType"]?.Value) ?? column.NativeType ?? "", @"\((\d+)\)");
        return size.Success ? int.Parse(size.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }

    /// <summary>Whether a bit string has just so many bits: PostgreSQL's bit(n) (bit varying and MySQL's BIT take fewer).</summary>
    public static bool BitExact(ColumnSchema column) => BitString(column) == "BitArray" && Native(column) == "bit" && BitLength(column) > 0;

    /// <summary>A bit string's pattern: ^[01]{8}$.</summary>
    public static string BitPattern(ColumnSchema column) =>
        BitLength(column) == 0 ? "^[01]*$" : "^[01]{" + (BitExact(column) ? "" : BitString(column) == "ulong" ? "1," : "0,") + BitLength(column) + "}$";

    /// <summary>An enum's values (CS_EnumValues: MySQL's ENUM and SET, PostgreSQL's enums and their arrays), in order;
    /// null for a column without.</summary>
    public static List<string> EnumValues(ColumnSchema column)
    {
        string text = Convert.ToString(column.ExtendedProperties["CS_EnumValues"]?.Value);
        if (string.IsNullOrEmpty(text))
            return null;
        return Regex.Matches(text, "'((?:[^']|'')*)'").Cast<Match>().Select(m => m.Groups[1].Value.Replace("''", "'")).ToList();
    }

    /// <summary>A MySQL SET: its value is some of its values, separated by commas.</summary>
    public static bool IsSet(ColumnSchema column) => Native(column) == "set" && EnumValues(column) != null;

    /// <summary>Whether a number is text in JSON ("9007199254740993"): one JavaScript's numbers would round, a bigint or
    /// a decimal of more than 15 digits (or of any number of them), or a list of them. The API reads both.</summary>
    public static bool AsText(ColumnSchema column) =>
        BitString(column) == null && (IsArray(column) ? Element(column) : Names.Type(column).TrimEnd('?')) switch
        {
            "long" or "ulong" => true,
            "decimal" => column.Precision is < 1 or > 15,
            _ => false,
        };

    /// <summary>A record's property's type: the column's, but text for a bit string.</summary>
    public static string ApiType(ColumnSchema column) => BitString(column) != null ? (column.AllowDBNull ? "string?" : "string") : Names.EntityType(column);

    public static bool RequiredMember(ColumnSchema column) => Names.Required(column) != "" && !IsValueType(column);

    /// <summary>The record's value of a column, from the entity's (entity.Flags): a bit string's as text.</summary>
    public static string FromEntity(ColumnSchema column, string value, string api)
    {
        string bang = column.AllowDBNull ? "" : "!";
        switch (BitString(column))
        {
            case "BitArray": return api + ".Bits(" + value + ")" + bang;
            case "ulong": return api + ".Bits(" + value + ", " + BitLength(column) + ")" + bang;
            default: return value;
        }
    }

    /// <summary>The entity's value of a column, from a request's (Flags): a bit string's from its text.</summary>
    public static string EntityValue(ColumnSchema column, string value, string api)
    {
        switch (BitString(column))
        {
            case "BitArray": return api + ".BitArray(" + value + ")" + (column.AllowDBNull ? "" : "!");
            case "ulong": return api + ".BitNumber(" + value + ")" + (column.AllowDBNull ? "" : " ?? 0");
            default: return value;
        }
    }

    // ---- defaults ----

    /// <summary>The column's default, as the database gives it (CS_Default: 'en-US'::character varying, now(),
    /// ((0)), CURRENT_TIMESTAMP); null for none.</summary>
    public static string Default(ColumnSchema column)
    {
        if (!Names.HasDefault(column))
            return null;
        string text = Convert.ToString(column.ExtendedProperties["CS_Default"]?.Value, Invariant) ?? "";
        if (Names.Dialect(column.Table.Database) == "MySQL")
            return text;
        return text.Trim().Equals("NULL", StringComparison.OrdinalIgnoreCase) ? null : text.Trim();
    }

    /// <summary>Whether a new row may leave a column out: it has a default (CreatedAt DEFAULT now(), Severity DEFAULT
    /// 'low'), which the database gives it. Its create request's property is optional, set only when it's given.</summary>
    /// A list that can't be null (text[] NOT NULL DEFAULT '{}') is optional only where its default is a list of values: EF
    /// Core never leaves a required list to the database, so a new row is given that list.
    public static bool Optional(ColumnSchema column) =>
        Default(column) != null && !Generated(column) && !(IsArray(column) && !column.AllowDBNull && Names.ArrayDefault(column) == null);

    /// <summary>A request property's type: nullable, so that one that isn't sent is known from one that's 0 or false (its
    /// [Required] says it has to be).</summary>
    public static string RequestType(ColumnSchema column) => ApiType(column).TrimEnd('?') + "?";

    /// <summary>The entity's value of a column, from a request's property: a column that can't be null has one (its
    /// [Required] has checked it).</summary>
    public static string Given(ColumnSchema column, string property, string api) =>
        EntityValue(column, property + (column.AllowDBNull || BitString(column) != null ? "" : IsValueType(column) ? "!.Value" : "!"), api);

    /// <summary>What's said of a null a request can't have (C#'s literal): a new row's column whose default is an
    /// expression, which leaving it out gives; or one that only stays as it is.</summary>
    public static string NullRefused(ColumnSchema column, string label, bool create) =>
        CsText(!create ? "Leave " + label + " out, or send it as it is. It can't be null."
            : "Leave " + label + " out to use the database default, or send " + A(column) + ". " + (column.AllowDBNull ? "To clear it, send null in an update." : "It can't be null."));

    // What a column takes, in a sentence.
    private static string A(ColumnSchema column) => BitString(column) != null ? "0s and 1s" : IsArray(column) ? "a list" : Names.Type(column).TrimEnd('?') switch
    {
        "string" => "text",
        "bool" => "true or false",
        "DateTime" or "DateTimeOffset" => "a date and time",
        "DateOnly" => "a date",
        "TimeOnly" or "TimeSpan" => "a time",
        "Guid" => "a GUID",
        string type => Number(type) ? "a number" : "a value",
    };

    // Leave expressions to the database. EF cannot distinguish an explicit null from an omitted expression
    // on insert, so reject that request instead of silently storing a different value.
    public static bool AcceptsNullOnCreate(ColumnSchema column) =>
        column.AllowDBNull && (!Optional(column) || Names.DefaultValue(column) != null && BitString(column) == null);

    public static string CreateDefault(ColumnSchema column) =>
        Optional(column) && BitString(column) == null ? Names.DefaultValue(column) : null;

    // ---- lists: their order, search and filters ----

    // what a list can sort and filter by: the simple types
    private static readonly HashSet<string> Comparable = new HashSet<string>
    {
        "string", "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double", "decimal",
        "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan", "Guid",
    };

    // and what no database compares, though it's text to .NET
    private static readonly HashSet<string> Incomparable = new HashSet<string>
    {
        "json", "jsonb", "xml", "geography", "geometry", "hierarchyid", "sql_variant", "image", "tsvector", "inet", "cidr",
        "macaddr", "interval", "bit varying", "varbit",
    };

    // the parameters a list has already, its locals (rows, pattern, total, items; e, its lambdas'), and the UI's list's
    // own in its address (q, its search), which a filter's name can't be
    private static readonly HashSet<string> ListParameters = new HashSet<string>
    {
        "page", "pageSize", "sort", "desc", "search", "db", "rows", "pattern", "isNumber", "number", "total", "items", "e", "q",
        "cancellationToken",
    };

    /// <summary>The column's database type, in lower case and without its size: varchar, numeric, text.</summary>
    public static string Native(ColumnSchema column)
    {
        string native = (column.NativeType ?? "").ToLowerInvariant();
        int size = native.IndexOf('(');
        return (size >= 0 ? native.Substring(0, size) : native).Trim();
    }

    // SQL Server's text, ntext and image: LIKE reads them, but nothing sorts or compares them
    private static bool Blob(ColumnSchema column) =>
        Native(column) is "text" or "ntext" or "image" && Provider(column.Table.Database) == "SqlSchemaProvider";

    /// <summary>Whether a list sorts by a column: a number, text, a date or time, a Guid, a bool (not bytes, JSON, XML,
    /// a spatial type, nor SQL Server's text and ntext).</summary>
    public static bool Sortable(ColumnSchema column) =>
        Comparable.Contains(Names.Type(column).TrimEnd('?')) && !Incomparable.Contains(Native(column)) && !Blob(column);

    /// <summary>Whether a list's search looks in a column: its text (char, varchar, text and the like).</summary>
    public static bool Searchable(ColumnSchema column)
    {
        string native = Native(column);
        return Names.Type(column).TrimEnd('?') == "string" && !Incomparable.Contains(native) &&
            (native.Contains("char") || native.Contains("text") || native.Contains("clob") || native is "citext" or "name" or "string" or "");
    }

    /// <summary>The columns a list searches.</summary>
    public static List<ColumnSchema> Searches(TableSchema table) => Names.Columns(table).Where(Searchable).ToList();

    /// <summary>The columns a list can sort by.</summary>
    public static List<ColumnSchema> Sorts(TableSchema table) => Names.Columns(table).Where(Sortable).ToList();

    /// <summary>The columns a list filters by (rows whose column is one of the values asked for): those of a key, its
    /// own, a foreign key's, or one another table's foreign key refers to. A child's rows are found by them, and the rows
    /// a page refers to.</summary>
    public static List<ColumnSchema> Filters(TableSchema table) =>
        Names.Columns(table).Where(c => (c.IsPrimaryKeyMember || c.IsForeignKeyMember || Referred(c)) && (Sortable(c) || IsBytes(c))).ToList();

    // whether another table's foreign key refers to a column
    private static bool Referred(ColumnSchema column) =>
        column.Table.Database.Tables.Cast<TableSchema>().SelectMany(t => t.ForeignKeys.Cast<TableKeySchema>())
            .Any(k => k.PrimaryKeyTable.Owner == column.Table.Owner && k.PrimaryKeyTable.Name == column.Table.Name &&
                      k.PrimaryKeyMemberColumns.Cast<MemberColumnSchema>().Any(m => m.Name == column.Name));

    /// <summary>A filter's query parameter: the column's property in camel case (productId), with Filter after it where
    /// the list has one of that name already (pageFilter), Value where it's a keyword (classValue), and a number where
    /// another column's has it.</summary>
    public static string Filter(ColumnSchema column) => ParameterNames(column.Table).Filters[column];

    /// <summary>Whether a column's C# type is a value type (int, not string): a nullable one is read with .Value.</summary>
    public static bool IsValueType(ColumnSchema column) => !IsArray(column) && (Names.ClrType(column).IsValueType || Names.ClrType(column) == typeof(System.Net.IPAddress));

    /// <summary>What escapes the search's text for LIKE (its wildcards, and SQL Server's [), with ! as the escape: a
    /// character that's plain in every dialect's string literals (MySQL's provider wrote \ as ESCAPE '\', which MySQL
    /// reads as an escaped quote: a syntax error).</summary>
    public static string LikeEscapes(TableSchema table) =>
        ".Replace(\"!\", \"!!\").Replace(\"%\", \"!%\").Replace(\"_\", \"!_\")" + (Provider(table.Database) == "SqlSchemaProvider" ? ".Replace(\"[\", \"![\")" : "");

    /// <summary>Whether the search lowers its text first (PostgreSQL's LIKE minds case).</summary>
    public static bool SearchLowers(TableSchema table) => Provider(table.Database) == "PostgreSQLSchemaProvider";

    /// <summary>The database's provider, by name: for SQL scripts (DdlSchemaProvider), the provider of the scripts'
    /// dialect (CS_Dialect).</summary>
    public static string Provider(DatabaseSchema database)
    {
        string name = database.Provider?.Name ?? "";
        if (name != "DdlSchemaProvider")
            return name;
        return Convert.ToString(database.ExtendedProperties["CS_Dialect"]?.Value) switch
        {
            "SqlServer" => "SqlSchemaProvider",
            "PostgreSQL" => "PostgreSQLSchemaProvider",
            "MySQL" => "MySQLSchemaProvider",
            "SQLite" => "SQLiteSchemaProvider",
            _ => name,
        };
    }

    /// <summary>The database's type for any value's text, in a CAST.</summary>
    public static string TextType(DatabaseSchema database) => Provider(database) switch
    {
        "SqlSchemaProvider" => "nvarchar(max)",
        "MySQLSchemaProvider" => "char",
        "PostgreSQLSchemaProvider" or "SQLiteSchemaProvider" => "text",
        _ => "varchar(4000)",
    };

    /// <summary>A whole-number column of the key: a search that's a number finds its row by it.</summary>
    public static bool NumberKey(ColumnSchema column) =>
        column.IsPrimaryKeyMember && Names.Type(column).TrimEnd('?') is "byte" or "short" or "int" or "long";

    /// <summary>A column's Zod schema: z.string(), z.number(), z.boolean(), z.enum([...]) for an enum, z.array(...)
    /// for an array; nullable where the column is (or, a new row's, where it has a default and may be left out).</summary>
    public static string Zod(ColumnSchema column, bool request, bool create = false, string exclude = "")
    {
        var values = EnumValues(column);
        string schema;
        if (BitString(column) != null)
            schema = request ? "z.string().regex(/" + BitPattern(column) + "/)" : "z.string()";
        else if (IsArray(column))
            // an array may hold nulls (any of PostgreSQL's)
            schema = "z.array(" + (AsText(column) ? ZodNumberText(Element(column), request) : values != null ? ZodEnum(values) : ZodOf(column, Element(column), request)) + ".nullable())";
        else if (values != null && IsSet(column))
            schema = request
                ? "z.string().refine((value) => value === \"\" || value.split(\",\").every((item) => " + TsArray(values) + ".includes(item)))"
                : "z.string()";
        else if (values != null)
            schema = ZodEnum(values);
        else if (AsText(column))
            schema = ZodNumberText(Names.Type(column).TrimEnd('?'), request);
        else
            schema = ZodOf(column, Names.Type(column).TrimEnd('?'), request);
        if (request && Limited(column))
            schema += ".max(" + column.Size + ")";
        if (request && Names.IsRowVersion(column))
            return schema + ".optional()";
        // a request can leave out what may be null (null on the C# side), and a new row what has a default; a response
        // always has it
        if (request && create && Optional(column))
            return schema + (AcceptsNullOnCreate(column) ? ".nullish()" : ".optional()");
        if (request && !create && Fixed(column, exclude))
            return schema + ".optional()"; // it can only be what it was
        return !column.AllowDBNull ? schema : request ? schema + ".nullish()" : schema + ".nullable()";
    }

    // A floating-point number that may be NaN or infinite is one of the client's own (Client.cst)
    private static string ZodOf(ColumnSchema column, string type, bool request) =>
        type is "double" or "float" && Provider(column.Table.Database) is not ("SqlSchemaProvider" or "MySQLSchemaProvider") ? request ? "floatSent" : "float" : ZodOf(type);

    private static string ZodOf(string type) => type switch
    {
        "bool" => "z.boolean()",
        "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong" or "float" or "double" or "decimal" => "z.number()",
        _ => "z.string()", // text, dates and times (ISO 8601), Guids, bytes (base64)
    };

    // A number that's text in JSON: what's sent is checked to be one.
    private static string ZodNumberText(string type, bool request) =>
        !request ? "z.string()" : type == "decimal" ? "z.string().regex(/^-?\\d+(\\.\\d+)?$/, \"Enter a number.\")" : "z.string().regex(/^-?\\d+$/, \"Enter a whole number.\")";

    // z.enum(["a", "b"]); an enum without values (PostgreSQL allows one) takes none
    private static string ZodEnum(List<string> values) => values.Count == 0 ? "z.never()" : "z.enum(" + TsArray(values) + ")";

    private static string TsArray(IEnumerable<string> values) => "[" + string.Join(", ", values.Select(Ts)) + "]";

    /// <summary>A TypeScript string literal: "text", escaped.</summary>
    public static string Ts(string text)
    {
        var builder = new System.Text.StringBuilder("\"");
        foreach (char c in text ?? "")
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < ' ' || c == (char)0x2028 || c == (char)0x2029)
                        builder.Append("\\u").Append(((int)c).ToString("x4"));
                    else
                        builder.Append(c);
                    break;
            }
        }
        return builder.Append('"').ToString();
    }

    /// <summary>A key or filter parameter's TypeScript type.</summary>
    public static string TypeScript(ColumnSchema column) =>
        Zod(column, false).StartsWith("z.number") || Zod(column, false).StartsWith("float") ? "number" : Zod(column, false).StartsWith("z.boolean") ? "boolean" : "string";

    /// <summary>The client's types of a table (its entity's name; its schema's is Schema after it): its list's sort,
    /// filter and options, and its requests (CreateProductRequest, with CreateProductRequestSchema), each with Record
    /// after it where a table's entity has its name.</summary>
    public static string TsSort(TableSchema table) => Own(table.Database, Names.Entity(table) + "Sort");

    public static string TsFilter(TableSchema table) => Own(table.Database, Names.Entity(table) + "Filter");

    public static string TsListOptions(TableSchema table) => Own(table.Database, Names.Entity(table) + "ListOptions");

    public static string TsCreate(TableSchema table) => Own(table.Database, "Create" + Names.Entity(table) + "Request");

    public static string TsUpdate(TableSchema table) => Own(table.Database, "Update" + Names.Entity(table) + "Request");

    /// <summary>The client's property for a table's calls: its set in camel case (lineItems).</summary>
    public static string ClientProperty(TableSchema table)
    {
        string name = char.ToLowerInvariant(Names.Set(table)[0]) + Names.Set(table).Substring(1);
        return name == "rowCounts" ? "rowCountRecords" : name;
    }

    // What every object of JavaScript's has: a request without a column of one's name seems to have it
    private static readonly HashSet<string> OnEveryObject = new HashSet<string>
        { "constructor", "hasOwnProperty", "isPrototypeOf", "propertyIsEnumerable", "toLocaleString", "toString", "valueOf" };

    /// <summary>The request a schema checks, in TypeScript: for a table with a column named like what every object has
    /// (constructor), a copy that has nothing but the request's own.</summary>
    public static string Sent(TableSchema table) =>
        Names.Columns(table).Any(c => OnEveryObject.Contains(Json(c))) ? "Object.assign(Object.create(null), request)" : "request";
}
