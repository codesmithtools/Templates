// What the templates share: the names and types the generated code uses for tables, columns and relationships, as EF
// Core's scaffolding would write them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CodeSmith.Engine;
using SchemaExplorer;

public static class Names
{
    /// <summary>Whether a table is left out (Exclude: tables separated by commas, sysdiagrams, aspnet_*), by its name or
    /// its schema and name (dbo.sysdiagrams); * and ? match any characters, in any case.</summary>
    public static bool Excluded(TableSchema table, string exclude) =>
        Globs(exclude).Any(glob => glob.IsMatch(table.Name) || glob.IsMatch(table.Owner + "." + table.Name));

    // An Exclude's patterns, made once (every relationship asks)
    private static Regex[] Globs(string exclude)
    {
        lock (GlobsOf)
        {
            if (!GlobsOf.TryGetValue(exclude ?? "", out var globs))
                GlobsOf[exclude ?? ""] = globs = (exclude ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Trim()).Where(p => p.Length > 0)
                    .Select(p => new Regex("^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase))
                    .ToArray();
            return globs;
        }
    }

    private static readonly Dictionary<string, Regex[]> GlobsOf = new Dictionary<string, Regex[]>();

    /// <summary>A database's tables, but those excluded and temporal tables' history tables (the database writes those,
    /// and EF Core reads them through their table: TemporalAsOf): the ones with an entity.</summary>
    public static List<TableSchema> Tables(DatabaseSchema database, string exclude) =>
        database.Tables.Cast<TableSchema>().Where(t => !Excluded(t, exclude) && !(Flag(t, "CS_IsHistoryTable") == true)).ToList();

    /// <summary>The database's dialect: SqlServer, PostgreSQL, MySQL or SQLite (SQL scripts': theirs; a schema snapshot's:
    /// the provider's it was taken with), or another provider's name.</summary>
    public static string Dialect(DatabaseSchema database)
    {
        string provider = database.Provider?.Name ?? "";
        if (provider == "DdlSchemaProvider")
            provider = System.Convert.ToString(database.ExtendedProperties["CS_Dialect"]?.Value) ?? provider;
        if (provider.Contains("PostgreSQL"))
            return "PostgreSQL";
        if (provider.Contains("MySQL"))
            return "MySQL";
        if (provider.Contains("SQLite"))
            return "SQLite";
        if (provider == "SqlSchemaProvider" || provider == "SqlServer")
            return "SqlServer";
        return provider;
    }

    /// <summary>The entity's class: the table's name in Pascal case, singular (Orders: Order); with its owner's in front
    /// when another owner has a table that would have the same name; with Entity after it when it's the name of a type
    /// the generated code uses (Task: TaskEntity, Guid: GuidEntity); and with a number when another table has that name
    /// all the same (Foo_Bar next to FooBar: FooBar2). No two differ only in case: their files would be one on Windows.</summary>
    public static string Entity(TableSchema table) => NamesOf(table).Entity;

    /// <summary>The DbSet: plural (Order: Orders; Task: Tasks).</summary>
    public static string Set(TableSchema table) => NamesOf(table).Set;

    /// <summary>The entity's configuration class: OrderConfiguration, or OrderEntityConfiguration where a table's entity
    /// has that name (a ProductConfiguration table: Product's is ProductEntityConfiguration).</summary>
    public static string Configuration(TableSchema table) => NamesOf(table).Configuration;

    private static (string Entity, string Set, string Configuration) NamesOf(TableSchema table) =>
        TableNames.GetValue(table.Database.Tables, Allocate)[(table.Owner, table.Name)];

    // The names of a database's tables, each once: worked out together, once for a database (a name depends on the other
    // tables': asking them each time took minutes for 600 tables). A schema read again is a new collection.
    private static readonly ConditionalWeakTable<TableSchemaCollection, Dictionary<(string, string), (string Entity, string Set, string Configuration)>> TableNames =
        new ConditionalWeakTable<TableSchemaCollection, Dictionary<(string, string), (string Entity, string Set, string Configuration)>>();

    private static Dictionary<(string, string), (string Entity, string Set, string Configuration)> Allocate(TableSchemaCollection tables)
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
        var entities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entity = new Dictionary<TableSchema, string>(itself);
        var set = new Dictionary<TableSchema, string>(itself);
        // of two tables with one name, the one called that keeps it (FooBar, not Foo_Bar); then by their names, so that the
        // same database always gives the same ones
        foreach (var table in names.Keys.OrderBy(t => names[t] == bare[t] && !Taken(names[t]) ? 0 : 1).ThenBy(t => t.Name == names[t] ? 0 : string.Equals(t.Name, names[t], StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(t => t.Owner, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal))
        {
            string name = names[table];
            entity[table] = Unique(entities, Taken(name) ? name + "Entity" : name);
            string plural = StringUtil.ToPlural(name);
            set[table] = Unique(sets, Taken(plural) ? StringUtil.ToPlural(entity[table]) : plural);
        }
        var used = new HashSet<string>(entities, StringComparer.OrdinalIgnoreCase);
        return names.Keys.ToDictionary(t => (t.Owner, t.Name), t =>
        {
            string configuration = entity[t] + "Configuration";
            if (used.Contains(configuration))
                configuration = entity[t] + "EntityConfiguration";
            return (entity[t], set[t], Unique(used, configuration));
        });
    }

    // The types an entity's name mustn't be: in its own namespace it would hide one the generated code uses there
    // (Task: async Task), and elsewhere it would be ambiguous with one a file imports (Guid, with ImplicitUsings).
    // Those of the namespaces every generated project imports (System, System.IO, System.Linq, System.Threading.Tasks,
    // ...), found by name, and the frameworks' the generated code uses (EF Core, ASP.NET Core, CSLA) or imports.
    private static readonly string[] Imports = { "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks" };
    private static readonly string[] Assemblies = { "System.Private.CoreLib", "System.Runtime", "System.Collections", "System.Console", "System.Linq", "System.Net.Http", "System.Threading" };
    private static readonly HashSet<string> Frameworks = new HashSet<string>
    {
        "DbContext", "DbContextOptions", "DbContextOptionsBuilder", "DbSet", "DbUpdateException", "DbUpdateConcurrencyException", "EF",
        "EntityState", "EntityTypeBuilder", "ModelBuilder",
        "Accepted", "Conflict", "Created", "Endpoint", "Host", "HttpContext", "Logger", "NoContent", "NotFound", "Ok", "Results", "Route",
        "RouteData", "RouteGroupBuilder", "StatusCodes", "TypedResults", "WebApplication",
        "ComponentBase", "Dispatcher", "EventCallback", "LayoutComponentBase", "MarkupString", "NavigationManager",
        "ApplicationContext", "BusinessBase", "BusinessListBase", "BusinessRule", "BusinessRules", "CommandBase", "DataPortal", "PropertyInfo",
        "ReadOnlyBase", "ReadOnlyListBase", "Rule", "Utilities", "ViewModel",
        "Validator", "ValidationException",
        // found by building the samples with a table for each name their code sees
        "BitArray", "ConcurrencyException", "DataNotFoundException", "DbException", "DeleteBehavior", "EfCore", "IDbContextTransaction",
        "IEndpointRouteBuilder", "IHostEnvironment", "ITransaction", "ITransactions", "JsonNumberHandling", "JsonNumberHandlingAttribute", "MaxLengthAttribute",
        "ProblemHttpResult", "RangeAttribute", "RequiredAttribute",
    };
    private static readonly Dictionary<string, bool> Seen = new Dictionary<string, bool>();

    private static bool Taken(string name)
    {
        lock (Seen)
        {
            if (!Seen.TryGetValue(name, out bool taken))
                Seen[name] = taken = Frameworks.Contains(name) || Imports.Any(n => new[] { "", "`1", "`2", "`3" }.Any(arity =>
                    Assemblies.Any(assembly => System.Type.GetType(n + "." + name + arity + ", " + assembly, false) is { IsPublic: true })));
            return taken;
        }
    }

    /// <summary>The schema for ToTable, or null for the database's own default (SQL Server's dbo, PostgreSQL's public):
    /// main on SQL Server and dbo on PostgreSQL are schemas like any other. The default is said too when another schema
    /// has something the database can take for that name (a view, a synonym): which one a bare name means depends on who's connected.</summary>
    public static string Schema(TableSchema table) =>
        string.IsNullOrEmpty(table.Owner) || table.Owner == DefaultSchema(table.Database) && !InSeveralSchemas(table) ? null : table.Owner;

    private static string DefaultSchema(DatabaseSchema database) => Dialect(database) switch
    {
        "SqlServer" => "dbo",
        "PostgreSQL" => "public",
        "SQLite" => "main",
        "MySQL" => database.Name,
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

    private static readonly ConditionalWeakTable<TableSchemaCollection, HashSet<string>> SharedNames = new ConditionalWeakTable<TableSchemaCollection, HashSet<string>>();

    /// <summary>The columns the entity has a property for: those with a .NET type. A column without one (SQL Server's
    /// geography, hierarchyid or sql_variant, PostgreSQL's point) would be an object, which EF Core can't map: the whole
    /// model would fail, so the entity leaves it out (EF Core's scaffolding does too).</summary>
    public static List<ColumnSchema> Columns(TableSchema table) => table.Columns.Cast<ColumnSchema>().Where(Mapped).ToList();

    /// <summary>Whether a column has a .NET type, so a property (see Columns). A temporal table's period columns have none:
    /// EF Core takes them as shadow properties only.</summary>
    public static bool Mapped(ColumnSchema column) => column.GetClrType(TypeMapping.Modern) != typeof(object) && !IsPeriod(column);

    /// <summary>Why a column has no property, for a comment where it would be.</summary>
    public static string Unmapped(ColumnSchema column) => IsPeriod(column)
        ? "a period column, which the database sets; EF.Property<DateTime>(e, \"" + column.Name + "\") reads it in a query"
        : "no .NET type, so EF Core can't map it; map it in a partial class of your own";

    // What a class has already, or a record (DTOs): a column of one's name (Equals) gets Value after it, as one of the
    // class's own name does (a record's second Equals is CS0102; a class's hides object's)
    private static readonly string[] Inherited =
        { "Equals", "GetHashCode", "GetType", "ToString", "Finalize", "MemberwiseClone", "Clone", "EqualityContract", "PrintMembers", "Deconstruct" };

    /// <summary>A column's property: its name in Pascal case (order_id: OrderId), not the class's own name nor one it
    /// has already (Equals: EqualsValue), and once, in any case (Id next to ID is Id2: in JSON both would be id).</summary>
    public static string Property(ColumnSchema column) => PropertyNames.GetValue(column.Table.Columns, columns =>
    {
        var names = new Dictionary<string, string>();
        var own = new HashSet<string>(Inherited) { Entity(column.Table) };
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ColumnSchema c in columns)
        {
            string name = Identifier(StringUtil.ToPascalCase(c.Name));
            if (own.Contains(name))
                name += "Value";
            for (int i = 2; !taken.Add(name); i++)
                name = Identifier(StringUtil.ToPascalCase(c.Name)) + i;
            names[c.Name] = name;
        }
        return names;
    })[column.Name];

    // A table's properties' names, worked out once
    private static readonly ConditionalWeakTable<ColumnSchemaCollection, Dictionary<string, string>> PropertyNames =
        new ConditionalWeakTable<ColumnSchemaCollection, Dictionary<string, string>>();

    /// <summary>
    /// The property's C# type: the column's (GetCSharpTypeName), except that a foreign key's column has the type of the
    /// key it refers to (an SQLite integer key is a long; the column referring to it may say int), and that key's of the
    /// one it refers to in turn. An array's items may be null, as any of PostgreSQL's may: int?[] (string[] says nothing
    /// of its items).
    /// </summary>
    public static string Type(ColumnSchema column)
    {
        var source = Source(column);
        if (source == column)
            return column.GetClrType(TypeMapping.Modern).GetElementType() is { IsValueType: true } && ClrType(column) != typeof(byte[])
                ? column.GetCSharpTypeName().Replace("[]", "?[]") : column.GetCSharpTypeName();
        string referenced = source.GetCSharpTypeName().TrimEnd('?');
        return column.AllowDBNull ? referenced + "?" : referenced;
    }

    // NpgsqlInet keeps the network prefix that IPAddress loses. The Csla business objects use the
    // provider-independent IPAddress, so only the EF master chooses this type.
    public static string EntityType(ColumnSchema column) => Type(column) switch
    {
        "System.Net.IPAddress" => "NpgsqlTypes.NpgsqlInet",
        "System.Net.IPAddress?" => "NpgsqlTypes.NpgsqlInet?",
        "System.Net.IPAddress[]" => "NpgsqlTypes.NpgsqlInet?[]",
        "System.Net.IPAddress[]?" => "NpgsqlTypes.NpgsqlInet?[]?",
        var type => type,
    };

    /// <summary>The property's .NET type, not nullable (Type's).</summary>
    public static Type ClrType(ColumnSchema column) => Source(column).GetClrType(TypeMapping.Modern);

    // The column at the end of a foreign key's chain, whose type the ones that refer to it have. Keys that refer to each
    // other have no end: the widest of their numbers is every one's.
    private static ColumnSchema Source(ColumnSchema column)
    {
        var path = new List<ColumnSchema> { column };
        while (true)
        {
            var next = Referenced(path[path.Count - 1]);
            if (next == null)
                return path[path.Count - 1];
            int seen = path.FindIndex(c => Same(c, next));
            if (seen >= 0)
                return path.Skip(seen).OrderByDescending(c => Array.IndexOf(Widths, c.GetClrType(TypeMapping.Modern)))
                    .ThenBy(c => c.Table.FullName + "." + c.Name, StringComparer.Ordinal).First();
            path.Add(next);
        }
    }

    private static readonly Type[] Widths = { typeof(byte), typeof(short), typeof(int), typeof(long), typeof(decimal) };

    // The column a foreign key's column refers to (not itself: a composite key to its own table has a tenant's), or null
    private static ColumnSchema Referenced(ColumnSchema column)
    {
        foreach (TableKeySchema key in column.Table.ForeignKeys)
        {
            int index = key.ForeignKeyMemberColumns.IndexOf(column);
            if (index >= 0 && index < key.PrimaryKeyMemberColumns.Count && !Same(key.PrimaryKeyMemberColumns[index].Column, column))
                return key.PrimaryKeyMemberColumns[index].Column;
        }
        return null;
    }

    private static bool Same(ColumnSchema a, ColumnSchema b) => a.Name == b.Name && a.Table.Name == b.Table.Name && a.Table.Owner == b.Table.Owner;

    /// <summary>"required " for a column a new row must set: one that can't be null and has no default of .NET's
    /// (a string; a number is 0 until set).</summary>
    public static string Required(ColumnSchema column) =>
        GivenByTheApplication(column) && DefaultValue(column) == null ? "required " : "";

    // A column that can't be null, whose type has no default of .NET's
    private static bool NeedsAValue(ColumnSchema column) => !column.AllowDBNull && !Type(column).EndsWith("?") && !ClrType(column).IsValueType;

    // and that isn't the database's to write (a rowversion, a computed column)
    private static bool GivenByTheApplication(ColumnSchema column) => NeedsAValue(column) && !IsRowVersion(column) && !IsComputed(column);

    /// <summary>A table's primary key columns, in the key's order (PRIMARY KEY (PostId, TagId): PostId, then TagId, whatever
    /// the order of the table's columns): the order Find takes their values in.</summary>
    public static IEnumerable<MemberColumnSchema> KeyColumns(TableSchema table) => table.PrimaryKey.MemberColumns.Cast<MemberColumnSchema>();

    /// <summary>Whether a key refers to its table's primary key (else HasPrincipalKey names the columns it refers to).</summary>
    public static bool RefersToPrimaryKey(TableKeySchema key) =>
        HasKey(key.PrimaryKeyTable) && key.PrimaryKeyMemberColumns.Count == key.PrimaryKeyTable.PrimaryKey.MemberColumns.Count &&
        KeyColumns(key.PrimaryKeyTable).All(c => key.PrimaryKeyMemberColumns.Any(p => p.Name == c.Name));

    /// <summary>A foreign key's columns, on its table, in the order of the columns they refer to: the primary key's where it
    /// refers to it (a foreign key may name them in another), else the foreign key's own.</summary>
    public static IEnumerable<MemberColumnSchema> ForeignKeyColumns(TableKeySchema key)
    {
        var columns = key.ForeignKeyMemberColumns.Cast<MemberColumnSchema>().ToList();
        if (!RefersToPrimaryKey(key))
            return columns;
        var referred = key.PrimaryKeyMemberColumns.Select(c => c.Name).ToList();
        return KeyColumns(key.PrimaryKeyTable).Select(c => columns[referred.IndexOf(c.Name)]).ToList();
    }

    /// <summary>Whether a foreign key is a relationship in the model: EF Core needs a key on both of its tables, and one it
    /// refers to can't be null (a unique key's columns that may be null are columns, and their index, without a
    /// relationship: see Unrelated).</summary>
    public static bool Related(TableKeySchema key) =>
        HasKey(key.ForeignKeyTable) && HasKey(key.PrimaryKeyTable) && (RefersToPrimaryKey(key) || Nullable(key) == null);

    // The first column a foreign key refers to that may be null, or null
    private static ColumnSchema Nullable(TableKeySchema key) =>
        key.PrimaryKeyMemberColumns.Cast<MemberColumnSchema>().Select(c => key.PrimaryKeyTable.Columns[c.Name]).FirstOrDefault(c => c.AllowDBNull);

    /// <summary>The foreign keys EF Core can't have as relationships, as the unique key they refer to may be null: a warning
    /// each, for the masters.</summary>
    public static List<string> Unrelated(DatabaseSchema database, string exclude) =>
        Tables(database, exclude).SelectMany(t => t.ForeignKeys.Cast<TableKeySchema>())
            .Where(k => !Excluded(k.PrimaryKeyTable, exclude) && HasKey(k.ForeignKeyTable) && HasKey(k.PrimaryKeyTable) && !Related(k))
            .Select(k => k.ForeignKeyTable.FullName + "." + string.Join(" and ", k.ForeignKeyMemberColumns.Select(c => c.Name)) + (k.ForeignKeyMemberColumns.Count == 1 ? " references" : " reference") +
                " nullable " + k.PrimaryKeyTable.FullName + "." + Nullable(k).Name + ". " + (k.ForeignKeyMemberColumns.Count == 1 ? "The column is" : "The columns are") +
                " included, but EF Core can't map this relationship.").ToList();

    /// <summary>Whether a foreign key is a relationship in the model, with tables excluded: neither of its tables is.</summary>
    public static bool Related(TableKeySchema key, string exclude) =>
        Related(key) && !Excluded(key.ForeignKeyTable, exclude) && !Excluded(key.PrimaryKeyTable, exclude);

    /// <summary>A foreign key's navigation, on its table: the table it refers to, unless a column or another navigation
    /// has that name. A key of a table to itself, and one of several to the same table, is named for its column, as EF
    /// Core's scaffolding names it: ParentId's is Parent, and AssignedTo's AssignedToNavigation (the column has that
    /// name).</summary>
    public static string Navigation(TableKeySchema key) => Navigation(key, "");

    /// <summary>A foreign key's navigation, with tables excluded (which have none).</summary>
    public static string Navigation(TableKeySchema key, string exclude) => Navigations(key.ForeignKeyTable, exclude)[(key, false)];

    /// <summary>The navigation back, on the table referred to: the referring table's set (LineItems), or its entity where
    /// a row has one at most (CustomerProfile), unless taken; for one of several keys of a table to this one, with its
    /// navigation (TicketAssignedToNavigations); for a key of a table to itself, Inverse and its navigation
    /// (InverseParent), as EF Core's scaffolding names it.</summary>
    public static string Inverse(TableKeySchema key) => Inverse(key, "");

    /// <summary>The navigation back, with tables excluded (which have none).</summary>
    public static string Inverse(TableKeySchema key, string exclude)
    {
        // A child can be refreshed independently. Its new keys still compare equal by name to the old ones.
        Relationships(key.ForeignKeyTable);
        return Navigations(key.PrimaryKeyTable, exclude)[(key, true)];
    }

    // A table's navigation names, to the tables its keys refer to and back from the tables that refer to it (a key of
    // the table to itself has both), each once.
    private static Dictionary<(TableKeySchema Key, bool Back), string> Navigations(TableSchema table, string exclude)
    {
        var namesByFilter = Relationships(table).Names;
        lock (namesByFilter)
        {
            if (namesByFilter.TryGetValue(exclude ?? "", out var known))
                return known;
            var taken = new HashSet<string>(table.Columns.Cast<ColumnSchema>().Select(Property)) { Entity(table) };
            var names = Forward(table, exclude, taken);
            foreach (TableKeySchema key in ReferencesTo(table, exclude))
                taken.Add(names[(key, true)] = Free(taken, SelfReference(key) ? "Inverse" + names[(key, false)] : Back(key, exclude), key));
            return namesByFilter[exclude ?? ""] = names;
        }
    }

    private static Dictionary<(TableKeySchema Key, bool Back), string> Forward(TableSchema table, string exclude, HashSet<string> taken)
    {
        var names = new Dictionary<(TableKeySchema, bool), string>();
        foreach (TableKeySchema key in table.ForeignKeys.Cast<TableKeySchema>().Where(k => Related(k, exclude)))
            taken.Add(names[(key, false)] = Free(taken, SelfReference(key) || Several(key, exclude) ? ColumnsName(key) ?? Entity(key.PrimaryKeyTable) : Entity(key.PrimaryKeyTable), key));
        return names;
    }

    private static string Back(TableKeySchema key, string exclude)
    {
        var table = key.ForeignKeyTable;
        string name = Several(key, exclude)
            ? Entity(table) + Forward(table, exclude, new HashSet<string>(table.Columns.Cast<ColumnSchema>().Select(Property)) { Entity(table) })[(key, false)]
            : null;
        return OneToOne(key) ? name ?? Entity(table) : name == null ? Set(table) : StringUtil.ToPlural(name);
    }

    private static string Free(HashSet<string> taken, string name, TableKeySchema key)
    {
        if (!taken.Contains(name))
            return name;
        if (!taken.Contains(name + "Navigation"))
            return name + "Navigation"; // as EF Core's scaffolding names it
        string by = name + "By" + string.Concat(key.ForeignKeyMemberColumns.Select(c => Identifier(StringUtil.ToPascalCase(c.Name))));
        for (int i = 2; taken.Contains(by); i++)
            by = name + i;
        return by;
    }

    // Whether a table has another key to the table this one refers to (and that is a relationship)
    private static bool Several(TableKeySchema key, string exclude) => !SelfReference(key) && OthersToo(key).Any(k => Related(k, exclude));

    private static IEnumerable<TableKeySchema> OthersToo(TableKeySchema key) =>
        key.ForeignKeyTable.ForeignKeys.Cast<TableKeySchema>().Where(k => k.Name != key.Name && Same(k.PrimaryKeyTable, key.PrimaryKeyTable));

    private static bool Same(TableSchema a, TableSchema b) => a.Name == b.Name && a.Owner == b.Owner;

    /// <summary>Whether a row referred to by a foreign key has one row referring to it at most: the key's columns are its
    /// table's primary key, or unique.</summary>
    public static bool OneToOne(TableKeySchema key)
    {
        var columns = new HashSet<string>(key.ForeignKeyMemberColumns.Select(c => c.Name));
        return key.ForeignKeyTable.HasPrimaryKey && columns.SetEquals(key.ForeignKeyTable.PrimaryKey.MemberColumns.Select(c => c.Name)) ||
            key.ForeignKeyTable.Indexes.Cast<IndexSchema>().Any(i => i.IsUnique && columns.SetEquals(IndexColumns(i).Select(c => c.Name)) &&
                Flag(i, "CS_HasExpressions") != true && AllRows(Text(i, "CS_FilterDefinition")));
    }

    // Whether an index's filter leaves out only rows without a value: ([Email] IS NOT NULL)
    private static bool AllRows(string filter) =>
        filter.Length == 0 || Regex.IsMatch(filter, @"^[\s(]*[\[""`]?[^\s()=<>]+[\]""`]?\s+IS\s+NOT\s+NULL[\s)]*$", RegexOptions.IgnoreCase);

    /// <summary>Whether a column is part of a unique key, not the primary key, that another table's foreign key refers to:
    /// EF Core takes it as an alternate key, which can't be changed once a row has it.</summary>
    public static bool AlternateKey(ColumnSchema column, string exclude) =>
        ReferencesTo(column.Table, exclude).Any(k => !RefersToPrimaryKey(k) && k.PrimaryKeyMemberColumns.Any(c => c.Name == column.Name));

    /// <summary>Match a database cascade. Otherwise leave the decision to the database, including when
    /// EF is tracking a dependent with a nullable foreign key (it would clear the key before deleting).</summary>
    public static string OnDelete(TableKeySchema key)
    {
        bool? cascades = Flag(key, "CS_CascadeDelete");
        bool required = key.ForeignKeyMemberColumns.Cast<MemberColumnSchema>().All(c => !c.AllowDBNull);
        return cascades == false ? "ClientNoAction" : cascades == true && !required ? "Cascade" : null;
    }

    private static bool SelfReference(TableKeySchema key) =>
        Same(key.ForeignKeyTable, key.PrimaryKeyTable);

    // A key's navigation by its columns, as EF Core's scaffolding has it: their properties' common start, without an Id
    // (or Guid) at its end (ParentId: Parent; ReferredBy: ReferredBy); null where they have none. A column that every key
    // to the table has (a tenant's) doesn't tell them apart, so it's left out.
    private static string ColumnsName(TableKeySchema key)
    {
        var own = key.ForeignKeyMemberColumns.Cast<MemberColumnSchema>().Where(c => !OthersToo(key).Any(k => k.ForeignKeyMemberColumns.Any(o => o.Name == c.Name))).ToList();
        var properties = (own.Count > 0 ? own : key.ForeignKeyMemberColumns.Cast<MemberColumnSchema>()).Select(c => Property(key.ForeignKeyTable.Columns[c.Name])).ToList();
        string name = properties[0];
        foreach (string property in properties.Skip(1))
        {
            int i = 0;
            while (i < name.Length && i < property.Length && name[i] == property[i])
                i++;
            name = name.Substring(0, i);
        }
        if (name.Length >= 3 && name.EndsWith("id", StringComparison.OrdinalIgnoreCase))
        {
            int strip = name.Length > 4 && name.EndsWith("guid", StringComparison.OrdinalIgnoreCase) ? 4 : 2;
            int end = name.Length - strip - 1;
            while (end >= 0 && !char.IsLetterOrDigit(name[end]))
                end--;
            if (end != 0)
                name = name.Substring(0, end + 1);
        }
        return name.Length == 0 ? null : name;
    }

    /// <summary>The foreign keys of the database's tables that refer to this one (and are relationships): its
    /// collections. Read from every table, as a provider's PrimaryKeys may not have them (SQLite's).</summary>
    public static IEnumerable<TableKeySchema> ReferencesTo(TableSchema table) => ReferencesTo(table, "");

    /// <summary>The foreign keys that refer to a table, with tables excluded (whose keys aren't relationships).</summary>
    public static IEnumerable<TableKeySchema> ReferencesTo(TableSchema table, string exclude)
    {
        var entry = Relationships(table);
        foreach (var source in entry.Sources)
            if (!ReferenceEquals(source.Keys, source.Table.Keys))
            {
                Relationships(source.Table);
                entry = Relationships(table);
                break;
            }
        return entry.Incoming.Where(k => Related(k, exclude));
    }

    // One pass over the foreign keys, in database order. Every key to a parent shares that parent's navigation names.
    // Refresh can replace a table's keys without replacing the table or the database's table collection.
    private sealed class RelationshipsOf(TableKeySchemaCollection keys)
    {
        public readonly TableKeySchemaCollection Keys = keys;
        public readonly List<TableKeySchema> Incoming = new();
        public readonly List<(TableSchema Table, TableKeySchemaCollection Keys)> Sources = new();
        public readonly Dictionary<string, Dictionary<(TableKeySchema, bool), string>> Names = new();
    }

    private static readonly ConditionalWeakTable<TableSchemaCollection, Dictionary<(string, string), RelationshipsOf>> ByTable = new();

    private static RelationshipsOf Relationships(TableSchema table)
    {
        var tables = table.Database.Tables;
        var index = ByTable.GetOrCreateValue(tables);
        var at = (table.Owner, table.Name);
        lock (index)
        {
            if (index.TryGetValue(at, out var entry) && ReferenceEquals(entry.Keys, table.Keys))
                return entry;
            index.Clear();
            foreach (TableSchema t in tables)
                index[(t.Owner, t.Name)] = new RelationshipsOf(t.Keys);
            foreach (TableSchema t in tables)
                foreach (TableKeySchema key in t.ForeignKeys)
                    if (index.TryGetValue((key.PrimaryKeyTable.Owner, key.PrimaryKeyTable.Name), out var parent))
                    {
                        parent.Incoming.Add(key);
                        if (parent.Sources.Count == 0 || !ReferenceEquals(parent.Sources[^1].Table, t))
                            parent.Sources.Add((t, t.Keys));
                    }
            return index[at];
        }
    }

    /// <summary>e.Id, or new { e.A, e.B } for several columns of the table.</summary>
    public static string Members(string parameter, TableSchema table, IEnumerable<MemberColumnSchema> columns)
    {
        var names = columns.Select(c => parameter + "." + Property(table.Columns[c.Name])).ToList();
        return names.Count == 1 ? names[0] : "new { " + string.Join(", ", names) + " }";
    }

    /// <summary>Whether a table's entity has a key: its primary key, but for one EF Core can't have (Unkeyable).</summary>
    public static bool HasKey(TableSchema table) => table.HasPrimaryKey && Unkeyable(table) == null;

    /// <summary>The column of a table's primary key that EF Core can't have in a key, so its entity has none (and is only
    /// read): one without a .NET type (SQL Server's hierarchyid), or whose type has no order (PostgreSQL's bit(8), inet);
    /// null where there's none.</summary>
    public static ColumnSchema Unkeyable(TableSchema table) =>
        !table.HasPrimaryKey ? null : KeyColumns(table).Select(c => table.Columns[c.Name])
            .FirstOrDefault(c => !Mapped(c) || !Ordered(c.GetClrType(TypeMapping.Modern)));

    private static bool Ordered(Type type) =>
        typeof(IComparable).IsAssignableFrom(type) || typeof(System.Collections.IStructuralComparable).IsAssignableFrom(type) ||
        type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IComparable<>));

    /// <summary>A single integer key the database doesn't number itself, nor has a default for (a sequence's next value):
    /// EF Core would otherwise leave it to it.</summary>
    public static bool NumberedByTheApplication(ColumnSchema column) =>
        SingleKey(column) && Integers.Contains(ClrType(column)) && Flag(column, "CS_IsIdentity") == false && !HasDefault(column);

    /// <summary>A column the database numbers that EF Core has to be told of: it knows by itself only of a single integer
    /// key, not of a decimal one (numeric(18,0) IDENTITY, Oracle's NUMBER), one of several, or a column that's no key.</summary>
    public static bool NumberedByTheDatabase(ColumnSchema column) =>
        Flag(column, "CS_IsIdentity") == true && !(SingleKey(column) && Integers.Contains(ClrType(column)));

    /// <summary>Whether the database gives a new row's column its value when the row has none: it numbers it, or has a
    /// default for it.</summary>
    public static bool HasDefault(ColumnSchema column) =>
        Flag(column, "CS_IsIdentity") == true || Text(column, "CS_Default").Trim().Length > 0 ||
        Dialect(column.Table.Database) == "MySQL" && Flag(column, "CS_ColumnDefaultIsNull") == false;

    private static bool SingleKey(ColumnSchema column) =>
        column.Table.HasPrimaryKey && column.Table.PrimaryKey.MemberColumns.Count == 1 && column.IsPrimaryKeyMember;

    private static readonly Type[] Integers = { typeof(int), typeof(long), typeof(short), typeof(byte), typeof(uint), typeof(ulong), typeof(ushort), typeof(sbyte) };

    /// <summary>A SQL Server rowversion: EF Core checks it for concurrency.</summary>
    public static bool IsRowVersion(ColumnSchema column) =>
        (column.NativeType == "timestamp" || column.NativeType == "rowversion") && column.GetClrType(TypeMapping.Modern) == typeof(byte[]);

    /// <summary>A computed column, or one the database always sets (GENERATED ALWAYS AS ROW START): EF Core never writes
    /// it.</summary>
    public static bool IsComputed(ColumnSchema column) => Flag(column, "CS_IsComputed") == true || Flag(column, "CS_IsGeneratedAlways") == true;

    /// <summary>A SQL Server system-versioned temporal table: IsTemporal, with its history table and period.</summary>
    public static bool IsTemporal(TableSchema table) => Flag(table, "CS_IsTemporal") == true && table.Columns.Cast<ColumnSchema>().Count(c => Flag(c, "CS_IsGeneratedAlways") == true) == 2;

    /// <summary>A temporal table's period, its start and its end.</summary>
    public static List<ColumnSchema> Period(TableSchema table) => table.Columns.Cast<ColumnSchema>().Where(IsPeriod).ToList();

    private static bool IsPeriod(ColumnSchema column) => Flag(column, "CS_IsGeneratedAlways") == true && IsTemporal(column.Table);

    /// <summary>A temporal table's history table's schema and name (dbo.ProductHistory), or nulls.</summary>
    public static (string Schema, string Name) History(TableSchema table)
    {
        string name = Text(table, "CS_HistoryTable").Replace("[", "").Replace("]", "");
        int dot = name.IndexOf('.');
        return name.Length == 0 ? (null, null) : dot < 0 ? (null, name) : (name.Substring(0, dot), name.Substring(dot + 1));
    }

    /// <summary>A table's triggers: SQL Server takes no OUTPUT on a table with one, so EF Core has to be told (HasTrigger),
    /// or every save fails.</summary>
    public static string[] Triggers(TableSchema table) =>
        Text(table, "CS_Triggers").Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();

    /// <summary>The indexes and unique constraints EF Core can have, but the primary key's: not one of expressions, nor of
    /// a column without a property, nor full-text and spatial ones.</summary>
    public static List<IndexSchema> Indexes(TableSchema table) => table.Indexes.Cast<IndexSchema>()
        .Where(i => !i.IsPrimaryKey && Flag(i, "CS_HasExpressions") != true && Flag(i, "CS_IsStatistics") != true && Flag(i, "CS_IsHypothetical") != true &&
            Regex.IsMatch(Text(i, "CS_IndexType"), "^(btree|normal|)$", RegexOptions.IgnoreCase) &&
            IndexColumns(i).Count > 0 && IndexColumns(i).All(c => table.Columns[c.Name] != null && Mapped(table.Columns[c.Name])))
        .GroupBy(i => i.Name).Select(g => g.First()).ToList();

    /// <summary>An index's columns, without those it only includes.</summary>
    public static List<MemberColumnSchema> IndexColumns(IndexSchema index)
    {
        var included = Text(index, "CS_IncludedColumns").Split(',').Select(c => c.Trim()).ToList();
        return index.MemberColumns.Cast<MemberColumnSchema>().Where(c => !included.Contains(c.Name)).ToList();
    }

    /// <summary>HasIndex and what an index has more: unique, some columns descending, a filter.</summary>
    public static string Index(IndexSchema index, TableSchema table)
    {
        var columns = IndexColumns(index);
        var descending = columns.Select(c => Flag(c, "CS_IsDescending") == true).ToList();
        string filter = Text(index, "CS_FilterDefinition");
        // SQLite names a unique constraint's index itself (sqlite_autoindex_Users_1), a name no one else can give one
        bool named = !string.IsNullOrEmpty(index.Name) && !index.Name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase);
        return "HasIndex(e => " + Members("e", table, columns) + (named ? ", " + CSharpString(index.Name) : "") + ")" +
            (index.IsUnique ? ".IsUnique()" : "") +
            (!descending.Contains(true) ? "" : !descending.Contains(false) ? ".IsDescending()" : ".IsDescending(" + string.Join(", ", descending.Select(d => d ? "true" : "false")) + ")") +
            (filter.Length > 0 ? ".HasFilter(" + CSharpString(filter) + ")" : "");
    }

    /// <summary>What a column's type has that its property's doesn't: a string's length (and that it's of a fixed length,
    /// or not Unicode, which an index on it needs to be used), and a decimal's precision, without which SQL Server's
    /// provider rounds to two decimals.</summary>
    public static List<string> Facets(ColumnSchema column)
    {
        var facets = new List<string>();
        var type = ClrType(column);
        string native = (column.NativeType ?? "").ToLowerInvariant();
        bool characters = type == typeof(string) && native.Contains("char"), bytes = type == typeof(byte[]) && (native.Contains("binary") || native == "raw");
        if ((characters || bytes) && column.Size > 0)
            facets.Add("HasMaxLength(" + column.Size.ToString(CultureInfo.InvariantCulture) + ")");
        if (Dialect(column.Table.Database) == "SqlServer" && characters && !native.StartsWith("n"))
            facets.Add("IsUnicode(false)");
        if (characters && (native == "char" || native == "nchar" || native == "character" || native == "bpchar") || bytes && native == "binary")
            facets.Add("IsFixedLength()");
        if (type == typeof(decimal) && !native.Contains("money") && Dialect(column.Table.Database) != "SQLite" && column.Precision > 0 && column.Scale >= 0 && column.Scale <= column.Precision)
            facets.Add("HasPrecision(" + column.Precision + ", " + column.Scale + ")");
        return facets;
    }

    /// <summary>A name's or a description's text in an XML comment, on one line.</summary>
    public static string Comment(string text) =>
        Regex.Replace(text ?? "", @"\s+", " ").Trim().Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>An entity's summary: its table's description, and the table.</summary>
    public static string Summary(TableSchema table)
    {
        string description = Comment(table.Description);
        return (description.Length == 0 ? "" : description + (".!?".Contains(description[description.Length - 1]) ? " " : ". ")) + "A row of " + Comment(table.Name) + ".";
    }

    /// <summary>A column type EF Core has to be told, where its provider's own for the property's type isn't the column's:
    /// json, jsonb and xml (a string would be sent as text); money, SQL Server's datetime (a datetime2 isn't equal to one, so
    /// a key of it isn't found) and text; and PostgreSQL's timestamp and timetz (Npgsql's DateTime is timestamptz),
    /// bit(n) (a bool is boolean, a BitArray bit varying) and an enum or another type of its own (a string is text).</summary>
    public static string ColumnType(ColumnSchema column)
    {
        if (column.NativeType == "json" || column.NativeType == "jsonb")
            return column.NativeType;
        string native = (column.NativeType ?? "").ToLowerInvariant();
        if ((native == "money" || native == "smallmoney") && ClrType(column) == typeof(decimal))
            return native;
        if (Dialect(column.Table.Database) == "SqlServer" && (native == "datetime" || native == "smalldatetime" || native == "text" || native == "ntext" || native == "xml" || native == "image"))
            return native;
        if (Dialect(column.Table.Database) != "PostgreSQL")
            return null;
        var type = column.GetClrType(TypeMapping.Modern);
        if ((column.NativeType == "timestamp" || column.NativeType == "timestamp without time zone") && type == typeof(DateTime))
            return "timestamp without time zone";
        if (native is "xml" or "xml[]" or "macaddr8" or "macaddr8[]")
            return native;
        if (column.NativeType == "timetz" || column.NativeType == "time with time zone")
            return "time with time zone";
        if (column.NativeType == "bit")
            return "bit(" + Math.Max(1, column.Size) + ")";
        if (StoreTypeString(column))
            return column.NativeType;
        return null;
    }

    /// <summary>A string column of a PostgreSQL type of the database's own (an enum, citext): Npgsql sends a string as
    /// text, which the column won't take, so its parameters have its type (Context.cst's StoreTypeStringMapping).</summary>
    public static bool StoreTypeString(ColumnSchema column) =>
        Dialect(column.Table.Database) == "PostgreSQL" && column.GetClrType(TypeMapping.Modern) == typeof(string) &&
        System.Convert.ToString(column.ExtendedProperties["CS_SystemType"]?.Value) == "USER-DEFINED";

    /// <summary>The converter a column's property needs, where its provider can't read or write its type as it is: its
    /// field in the configuration (Converters has them), or null. PostgreSQL's timestamptz takes UTC (Utc), a bit(1) is a
    /// bool (Bit); MySql.EntityFrameworkCore reads a DATE as a DateTime (Date) and a TIME as a TimeSpan (Time).</summary>
    public static string Converter(ColumnSchema column)
    {
        string dialect = Dialect(column.Table.Database);
        var type = column.GetClrType(TypeMapping.Modern);
        if (dialect == "PostgreSQL" && type == typeof(DateTime) && (column.NativeType == "timestamptz" || column.NativeType == "timestamp with time zone"))
            return "Utc";
        if (dialect == "PostgreSQL" && type == typeof(bool) && column.NativeType == "bit")
            return "Bit";
        if (dialect == "MySQL" && type == typeof(DateOnly))
            return "Date";
        if (dialect == "MySQL" && type == typeof(TimeOnly))
            return "Time";
        return null;
    }

    /// <summary>The converters' fields, for a configuration's columns: each one's declaration, with what it's for.</summary>
    public static List<string> Converters(IEnumerable<ColumnSchema> columns)
    {
        var used = new HashSet<string>(columns.Select(Converter).Where(c => c != null));
        var fields = new List<string>();
        if (used.Contains("Utc"))
            fields.Add("// timestamptz takes UTC: a local time is made UTC, and one of no kind is taken as UTC; it reads as UTC\n" +
                "    private static readonly ValueConverter<System.DateTime, System.DateTime> Utc = new(\n" +
                "        v => v.Kind == System.DateTimeKind.Local ? v.ToUniversalTime() : System.DateTime.SpecifyKind(v, System.DateTimeKind.Utc),\n" +
                "        v => System.DateTime.SpecifyKind(v, System.DateTimeKind.Utc));");
        if (used.Contains("Bit"))
            fields.Add("// bit(1): Npgsql's is a BitArray\n" +
                "    private static readonly ValueConverter<bool, System.Collections.BitArray> Bit = new(v => new System.Collections.BitArray(new[] { v }), v => v[0]);");
        if (used.Contains("Date"))
            fields.Add("// a DATE: MySql.EntityFrameworkCore reads a DateTime\n" +
                "    private static readonly ValueConverter<System.DateOnly, System.DateTime> Date = new(v => v.ToDateTime(System.TimeOnly.MinValue), v => System.DateOnly.FromDateTime(v));");
        if (used.Contains("Time"))
            fields.Add("// a TIME: MySql.EntityFrameworkCore reads a TimeSpan\n" +
                "    private static readonly ValueConverter<System.TimeOnly, System.TimeSpan> Time = new(v => v.ToTimeSpan(), v => System.TimeOnly.FromTimeSpan(v));");
        return fields;
    }

    /// <summary>Map a literal and its sentinel together. A nullable property's sentinel is the literal too, so
    /// an explicit null is written. Expressions and generated keys stay with the database.</summary>
    public static List<string> Default(ColumnSchema column)
    {
        var settings = new List<string>();
        if (!HasColumnDefault(column))
            return settings;
        var (literal, clrDefault) = Literal(column);
        if (literal == null)
        {
            string sql = Text(column, "CS_Default");
            if (MySqlValue(column, sql))
                sql = "'" + sql.Replace("'", "''") + "'";
            settings.Add("HasDefaultValueSql(" + CSharpString(sql.Trim()) + ")");
        }
        else if (!clrDefault || column.AllowDBNull)
        {
            settings.Add("HasDefaultValue(" + literal + ")");
            if (column.AllowDBNull || ClrType(column).IsValueType)
                settings.Add("HasSentinel(" + literal + ")");
        }
        return settings;
    }

    // A nullable backing field lets EF tell an unset value from an explicit zero when the default
    // is an expression. Generated keys are always supplied by the database.
    public static bool NeedsBackingField(ColumnSchema column) =>
        !column.AllowDBNull && !column.IsPrimaryKeyMember && HasColumnDefault(column) && ClrType(column).IsValueType &&
        !Type(column).EndsWith("?") && DefaultValue(column) == null;

    /// <summary>A literal initializer for a new entity, including a nullable property's zero or false.</summary>
    public static string Initial(ColumnSchema column)
    {
        var (literal, clrDefault) = Literal(column);
        if (literal == null && NeedsAValue(column) && !GivenByTheApplication(column))
            return " = null!;"; // the database's
        return literal == null || clrDefault && !column.AllowDBNull ? "" : " = " + literal + ";";
    }

    private static bool HasColumnDefault(ColumnSchema column) =>
        HasDefault(column) && !IsRowVersion(column) && !IsComputed(column) && Flag(column, "CS_IsIdentity") != true;

    // MySQL gives the actual value unquoted, including whitespace and the empty string.
    private static bool MySqlValue(ColumnSchema column, string text) =>
        Dialect(column.Table.Database) == "MySQL" &&
        !Text(column, "CS_ColumnExtra").ToUpperInvariant().Contains("DEFAULT_GENERATED") &&
        !(ClrType(column) == typeof(DateTime) && Regex.IsMatch(text, @"^current_timestamp(\(\d*\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    /// <summary>A C# value of the property's type, or null when only the database knows it.</summary>
    public static string DefaultValue(ColumnSchema column) => Literal(column).Literal;

    private static (string Literal, bool ClrDefault) Literal(ColumnSchema column)
    {
        if (!HasColumnDefault(column) || column.IsPrimaryKeyMember)
            return (null, false);
        string text = Text(column, "CS_Default");
        var type = ClrType(column);
        bool value = MySqlValue(column, text);
        if (!value)
        {
            text = Unwrap(text.Trim());
            if (Dialect(column.Table.Database) == "PostgreSQL")
            {
                // Only strip a plain cast to the column type. A cast with a length or scale can change the value.
                var cast = Regex.Match(text, @"::([\w."" ]+)$");
                if (cast.Success && (cast.Groups[1].Value.Trim('"').Equals(column.NativeType, StringComparison.OrdinalIgnoreCase) ||
                    type == typeof(string) && cast.Groups[1].Value is "character varying" or "text"))
                    text = Unwrap(text.Substring(0, cast.Index).Trim());
            }
            if (type != typeof(string) && Regex.Match(text, @"^'([^']*)'$") is { Success: true } quoted)
                text = quoted.Groups[1].Value;
        }
        return DefaultLiteral(text, type, value);
    }

    // An extended property that's true or false, or null where the provider gives none; and one that's text, or ""
    private static bool? Flag(SchemaObjectBase item, string name) =>
        bool.TryParse(System.Convert.ToString(item.ExtendedProperties[name]?.Value), out bool flag) ? flag : null;

    private static string Text(SchemaObjectBase item, string name) =>
        System.Convert.ToString(item.ExtendedProperties[name]?.Value, CultureInfo.InvariantCulture) ?? "";

    // A default without the parentheses SQL Server keeps around it: ((0)), (N'x'), (getdate())
    private static string Unwrap(string text)
    {
        while (text.Length > 1 && text[0] == '(' && text[text.Length - 1] == ')' && Balanced(text.Substring(1, text.Length - 2)))
            text = text.Substring(1, text.Length - 2).Trim();
        return text;
    }

    private static bool Balanced(string text)
    {
        int depth = 0;
        bool quoted = false;
        foreach (char c in text)
            if (c == '\'')
                quoted = !quoted;
            else if (!quoted && c == '(')
                depth++;
            else if (!quoted && c == ')' && --depth < 0)
                return false;
        return !quoted && depth == 0;
    }

    // A default as a C# literal of the property's type, and whether it's .NET's default for it: a number, true or false,
    // a string ('x', N'x'; MySQL's unquoted). Null for anything else: an expression, a lossy conversion, a value outside the CLR range.
    private static (string Literal, bool ClrDefault) DefaultLiteral(string text, Type type, bool value)
    {
        var invariant = CultureInfo.InvariantCulture;
        if (type == typeof(string))
        {
            if (value)
                return (CSharpString(text), false);
            var quoted = Regex.Match(text, @"^[Nn]?'((?:[^']|'')*)'$");
            return (quoted.Success ? CSharpString(quoted.Groups[1].Value.Replace("''", "'")) : null, false);
        }
        if (type == typeof(bool))
        {
            var bit = Regex.Match(text, @"^(?:[Bb]?'([01])'(?:::""?bit""?)?|([01]))$");
            string truth = bit.Success ? (bit.Groups[1].Value + bit.Groups[2].Value == "1" ? "true" : "false")
                : text.Equals("true", StringComparison.OrdinalIgnoreCase) ? "true" : text.Equals("false", StringComparison.OrdinalIgnoreCase) ? "false" : null;
            return (truth, truth == "false");
        }
        if (type == typeof(Guid) && Guid.TryParseExact(text, "D", out var guid))
            return ("new global::System.Guid(" + CSharpString(guid.ToString("D")) + ")", guid == Guid.Empty);
        if (type == typeof(DateTimeOffset) && DateTimeOffset.TryParseExact(text,
            new[] { "yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz" }, invariant, DateTimeStyles.None, out var offset))
            return (FormattableString.Invariant($"new global::System.DateTimeOffset({offset.Ticks}L, global::System.TimeSpan.FromMinutes({offset.Offset.TotalMinutes}))"), offset == default);
        if (type == typeof(DateOnly) && DateOnly.TryParseExact(text, "yyyy-MM-dd", invariant, DateTimeStyles.None, out var date))
            return (FormattableString.Invariant($"new global::System.DateOnly({date.Year}, {date.Month}, {date.Day})"), date == default);
        if (type == typeof(DateTime) && DateTime.TryParseExact(text,
            new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF" }, invariant, DateTimeStyles.None, out var stamp))
            return ("new global::System.DateTime(" + stamp.Ticks.ToString(invariant) + "L)", stamp == default);
        if ((type == typeof(TimeOnly) || type == typeof(TimeSpan)) && TimeOnly.TryParseExact(text,
            new[] { "HH:mm", "HH:mm:ss.FFFFFFF" }, invariant, DateTimeStyles.None, out var time))
            return ("new global::System." + type.Name + "(" + time.Ticks.ToString(invariant) + "L)", time == default);
        var bits = Regex.Match(text, @"^[Bb]'([01]{1,64})'$");
        if (bits.Success)
            text = System.Convert.ToUInt64(bits.Groups[1].Value, 2).ToString(invariant);
        if (!Regex.IsMatch(text, @"^[+-]?[0-9]+(\.[0-9]+)?([eE][+-]?[0-9]+)?$"))
            return (null, false);
        text = text.TrimStart('+');
        if (type == typeof(double) && double.TryParse(text, NumberStyles.Float, invariant, out var d) && double.IsFinite(d))
            return (d.ToString("R", invariant) + "d", d == 0);
        if (type == typeof(float) && float.TryParse(text, NumberStyles.Float, invariant, out var f) && float.IsFinite(f))
            return (f.ToString("R", invariant) + "f", f == 0);
        // Decimal.TryParse rounds excess fractional digits. Don't emit a rounded literal.
        if (!decimal.TryParse(text, NumberStyles.Number, invariant, out decimal number))
            return (null, false);
        string Digits(string s) => s.Replace(".", "").TrimStart('-', '0');
        if (Digits(text) != Digits(number.ToString(invariant)))
            return (null, false);
        bool whole = number == decimal.Truncate(number) && !text.Contains(".");
        string literal =
            type == typeof(int) && whole && int.TryParse(text, NumberStyles.AllowLeadingSign, invariant, out _) ? text :
            type == typeof(long) && whole && long.TryParse(text, NumberStyles.AllowLeadingSign, invariant, out _) ? text + "L" :
            type == typeof(short) && whole && short.TryParse(text, NumberStyles.AllowLeadingSign, invariant, out _) ? "(short)" + text :
            type == typeof(byte) && whole && byte.TryParse(text, NumberStyles.None, invariant, out _) ? "(byte)" + text :
            type == typeof(sbyte) && whole && sbyte.TryParse(text, NumberStyles.AllowLeadingSign, invariant, out _) ? "(sbyte)" + text :
            type == typeof(ushort) && whole && ushort.TryParse(text, NumberStyles.None, invariant, out _) ? "(ushort)" + text :
            type == typeof(uint) && whole && uint.TryParse(text, NumberStyles.None, invariant, out _) ? text + "u" :
            type == typeof(ulong) && whole && ulong.TryParse(text, NumberStyles.None, invariant, out _) ? text + "ul" :
            type == typeof(decimal) ? text + "m" : null;
        return (literal, literal != null && number == 0);
    }

    /// <summary>An array's default as a list in C# and TypeScript: '{}'::text[] is [], '{a,"b c"}' ["a", "b c"], '{1,2}'
    /// [1, 2]; null for one that isn't such a list (an expression, a null item, an array of arrays, of another type).</summary>
    public static string ArrayDefault(ColumnSchema column, bool forClient = false)
    {
        var element = ClrType(column).GetElementType();
        if (element == null || ClrType(column) == typeof(byte[]) || !HasColumnDefault(column))
            return null;
        string text = Unwrap(Text(column, "CS_Default").Trim());
        text = Regex.Replace(text, @"::(?:[\w\s""-]+\[\]|ARRAY)$", "").Trim();
        if (!Regex.IsMatch(text, @"^'\{(?:[^']|'')*\}'$"))
            return null;
        string literal = text.Substring(1, text.Length - 2).Replace("''", "'");
        var items = new List<string>();
        var item = new System.Text.StringBuilder();
        bool quoted = false, wasQuoted = false;
        string Item()
        {
            string value = wasQuoted ? item.ToString() : item.ToString().Trim();
            if (!wasQuoted && value.Equals("NULL", StringComparison.OrdinalIgnoreCase))
                return null;
            if (element == typeof(string))
                return CSharpString(value);
            if (element == typeof(bool))
                value = value == "t" ? "true" : value == "f" ? "false" : value;
            var (code, _) = DefaultLiteral(value, element, false);
            if (!forClient || code == null || element == typeof(bool))
                return code;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                Math.Abs(number) <= 9007199254740991 ? number.ToString("R", CultureInfo.InvariantCulture) : null;
        }
        for (int i = 1; i < literal.Length - 1; i++)
        {
            char c = literal[i];
            if (c == '\\' && i + 1 < literal.Length - 1)
                item.Append(literal[++i]);
            else if (c == '"')
            {
                quoted = !quoted;
                wasQuoted = true;
            }
            else if (c == '{' && !quoted)
                return null;
            else if (c == ',' && !quoted)
            {
                items.Add(Item());
                item.Clear();
                wasQuoted = false;
            }
            else
                item.Append(c);
        }
        if (item.Length > 0 || wasQuoted || items.Count > 0)
            items.Add(Item());
        return quoted || items.Contains(null) ? null : "[" + string.Join(", ", items) + "]";
    }

    // A C# string literal (a database's names and defaults can have quotes, backslashes and line breaks)
    public static string CSharpString(string text) =>
        "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t")
            .Replace("\u0085", "\\u0085").Replace("\u2028", "\\u2028").Replace("\u2029", "\\u2029") + "\"";

    // A C# identifier: a name that starts with a digit gets an underscore; other characters go.
    private static string Identifier(string name)
    {
        var chars = (name ?? "").Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray();
        string identifier = new string(chars);
        return identifier.Length == 0 ? "_" : char.IsDigit(identifier[0]) ? "_" + identifier : identifier;
    }
}
