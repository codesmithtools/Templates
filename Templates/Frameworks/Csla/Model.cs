// What the CSLA templates share: the object model a database gives (which tables are editable roots, which are children
// of which, their read-only lists and name/value lists), and the names, types and rules of what's generated. Names.cs
// (the entities' templates') names the EF Core side, and the business objects' names start from it.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CodeSmith.Engine;
using SchemaExplorer;

public sealed class Model
{
    private static readonly ConditionalWeakTable<DatabaseSchema, Dictionary<string, Model>> Models = new();

    /// <summary>A database's model with the master's settings: built once, for every template that asks.</summary>
    public static Model Of(DatabaseSchema database, string exclude, string children)
    {
        var models = Models.GetOrCreateValue(database);
        string key = (exclude ?? "") + "\n" + (children ?? "");
        lock (models)
        {
            if (!models.TryGetValue(key, out var model))
                models[key] = model = new Model(database, exclude ?? "", children ?? "");
            return model;
        }
    }

    private readonly string _exclude;
    private readonly List<Regex> _excluded;
    private readonly Dictionary<TableSchema, TableKeySchema> _parentKeys = new();
    private readonly Dictionary<TableSchema, string> _why = new();

    /// <summary>The tables that have business objects: those not excluded, with a primary key.</summary>
    public List<TableSchema> Tables { get; }

    /// <summary>What the model left out, and why (Model.md lists them).</summary>
    public List<string> Notes { get; } = new();

    /// <summary>Those of the notes that say a table's key can't be an object's: generating warns with them.</summary>
    public List<string> KeyNotes { get; } = new();

    private void LeaveOut(string note)
    {
        Notes.Add(note);
        KeyNotes.Add(note);
    }

    private Model(DatabaseSchema database, string exclude, string children)
    {
        _exclude = exclude;
        _excluded = exclude.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(glob => glob.Trim()).Where(glob => glob.Length > 0)
            .Select(glob => new Regex("^" + Regex.Escape(glob).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase))
            .ToList();

        Tables = new List<TableSchema>();
        var written = Names.Tables(database, exclude);
        foreach (TableSchema table in database.Tables)
        {
            if (Names.Excluded(table, exclude))
                Notes.Add($"`{table.Name}` is excluded (Exclude).");
            else if (!written.Contains(table))
                Notes.Add($"`{table.Name}` is a temporal table's history: the database writes it.");
            else if (!table.HasPrimaryKey)
                Notes.Add($"`{table.Name}` has no primary key: a business object couldn't save it.");
            else if (Names.Unkeyable(table) is ColumnSchema part)
                LeaveOut($"`{table.Name}`'s key has `{part.Name}` ({part.NativeType}), which EF Core can't have in a key: a business object couldn't save it.");
            else if (Key(table).FirstOrDefault(IsList) is ColumnSchema list)
                LeaveOut($"`{table.Name}`'s key has `{list.Name}` ({list.NativeType}), a list: a page's address can't have one.");
            else
            {
                foreach (MemberColumnSchema column in table.PrimaryKey.MemberColumns)
                    if (Excluded(table.Name + "." + column.Name))
                        throw new ArgumentException($"Exclude: {table.Name}.{column.Name} is in the table's primary key, which a business object needs.");
                Tables.Add(table);
            }
        }

        // the Children setting first ("Profiles: Account, Cart; ..."), then what the keys say
        foreach (string entry in children.Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.Trim().Length == 0)
                continue;
            string[] parts = entry.Split(':');
            if (parts.Length != 2)
                throw new ArgumentException($"Children: \"{entry.Trim()}\" isn't \"Parent: Child, Child\".");
            TableSchema parent = Find(parts[0].Trim(), "Children");
            foreach (string name in parts[1].Split(',').Select(n => n.Trim()).Where(n => n.Length > 0))
            {
                TableSchema child = Find(name, "Children");
                var key = ForeignKeys(child).FirstOrDefault(k => Same(k.PrimaryKeyTable, parent) && Names.RefersToPrimaryKey(k))
                    ?? throw new ArgumentException($"Children: {child.Name} has no foreign key to the primary key of {parent.Name}.");
                if (Same(child, parent) || AncestorsOf(parent).Any(t => Same(t, child)))
                    throw new ArgumentException($"Children: {child.Name} can't be a child of {parent.Name}, which is its own child.");
                _parentKeys[child] = key;
                _why[child] = "the Children setting";
            }
        }
        foreach (TableSchema table in Tables.Where(t => !_parentKeys.ContainsKey(t)))
        {
            // a child's key starts with its parent's (identifying: the longest such key, OrderLine's before Order's), or
            // its parent's deletes cascade to it; in the table's column order, the same from every provider (theirs
            // differ: by the keys' names, or as they were made)
            var candidates = ForeignKeys(table)
                .Where(k => !Same(k.PrimaryKeyTable, table) && Tables.Any(t => Same(t, k.PrimaryKeyTable)) && Names.RefersToPrimaryKey(k))
                .Select(k => (Key: k, Identifying: Identifying(k), Cascades: Cascades(k)))
                .Where(c => c.Identifying || c.Cascades)
                .OrderBy(c => c.Identifying ? 0 : 1)
                .ThenByDescending(c => c.Identifying ? c.Key.ForeignKeyMemberColumns.Count : 0);
            foreach (var candidate in candidates)
            {
                if (AncestorsOf(candidate.Key.PrimaryKeyTable).Any(t => Same(t, table)))
                    continue;
                _parentKeys[table] = candidate.Key;
                _why[table] = candidate.Identifying
                    ? $"its key starts with {Possessive(candidate.Key.PrimaryKeyTable.Name)}"
                    : $"deleting {A(candidate.Key.PrimaryKeyTable.Name)} row deletes its rows";
                break;
            }
        }
    }

    private TableSchema Find(string name, string setting) =>
        Tables.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Names.Entity(t), name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"{setting}: there's no table {name} (or it's excluded, or has no primary key).");

    private static bool Same(TableSchema a, TableSchema b) => a.Owner == b.Owner && a.Name == b.Name;

    // A key of the primary key's first columns, in the table's order (GroupMember's GroupId of GroupId, CustomerId; not
    // its CustomerId), and not all of them (all of them is a one-to-one extension).
    private static bool Identifying(TableKeySchema key)
    {
        var primary = Names.KeyColumns(key.ForeignKeyTable).Select(c => c.Name).ToList();
        var columns = key.ForeignKeyMemberColumns.Cast<MemberColumnSchema>().Select(c => c.Name).ToList();
        return columns.Count < primary.Count && new HashSet<string>(columns).SetEquals(primary.Take(columns.Count));
    }

    /// <summary>A table's foreign keys in the order of their columns in the table (then their names): a provider gives
    /// them in its own order (PostgreSQL's by name, MySQL's as they were made), which would change which is a child's
    /// parent and which fetch a list has.</summary>
    public static List<TableKeySchema> ForeignKeys(TableSchema table) =>
        table.ForeignKeys.Cast<TableKeySchema>()
            .OrderBy(k => string.Join(",", k.ForeignKeyMemberColumns.Cast<MemberColumnSchema>().Select(c => table.Columns.IndexOf(table.Columns[c.Name]).ToString("D4"))), StringComparer.Ordinal)
            .ThenBy(k => k.Name, StringComparer.Ordinal)
            .ToList();

    private static bool Cascades(TableKeySchema key) =>
        bool.TryParse(Convert.ToString(key.ExtendedProperties["CS_CascadeDelete"]?.Value), out bool cascades) && cascades;

    private bool Excluded(string name) => _excluded.Any(r => r.IsMatch(name));

    // ---- the object model ----

    /// <summary>Whether a table is a child: an editable child in its parent's list, saved with its root.</summary>
    public bool IsChild(TableSchema table) => _parentKeys.ContainsKey(Table(table));

    /// <summary>A child's foreign key to its parent.</summary>
    public TableKeySchema ParentKey(TableSchema table) => _parentKeys[Table(table)];

    /// <summary>A child's parent's table.</summary>
    public TableSchema Parent(TableSchema table) => Table(ParentKey(table).PrimaryKeyTable);

    /// <summary>The tables whose rows are a table's children, in the database's order.</summary>
    public List<TableSchema> ChildrenOf(TableSchema table) =>
        Tables.Where(t => _parentKeys.TryGetValue(t, out var key) && Same(key.PrimaryKeyTable, table)).ToList();

    /// <summary>Every table below a table: its children, theirs, and so on (deepest last).</summary>
    public List<TableSchema> DescendantsOf(TableSchema table)
    {
        var descendants = new List<TableSchema>();
        foreach (var child in ChildrenOf(table))
        {
            descendants.Add(child);
            descendants.AddRange(DescendantsOf(child));
        }
        return descendants;
    }

    /// <summary>A child's parent, its parent's parent, and so on to the root.</summary>
    public List<TableSchema> AncestorsOf(TableSchema table)
    {
        var ancestors = new List<TableSchema>();
        for (var t = Table(table); t != null && _parentKeys.TryGetValue(t, out var key); t = Table(key.PrimaryKeyTable))
        {
            if (ancestors.Any(a => Same(a, key.PrimaryKeyTable)))
                break;
            ancestors.Add(Table(key.PrimaryKeyTable));
        }
        return ancestors;
    }

    /// <summary>Why a table is a child (Model.md).</summary>
    public string WhyChild(TableSchema table) => _why[Table(table)];

    /// <summary>The model's own instance of a table (a key's tables are other instances of the same table).</summary>
    public TableSchema Table(TableSchema table) => Tables.FirstOrDefault(t => Same(t, table)) ?? table;

    /// <summary>The columns a table's objects have: the entity's (one with a .NET type) but the excluded.</summary>
    public List<ColumnSchema> Columns(TableSchema table) =>
        Names.Columns(table).Where(c => !Excluded(table.Name + "." + c.Name)).ToList();

    /// <summary>The primary key's columns.</summary>
    public static List<ColumnSchema> Key(TableSchema table) =>
        table.PrimaryKey.MemberColumns.Cast<MemberColumnSchema>().Select(c => table.Columns[c.Name]).ToList();

    /// <summary>A child's columns that hold its parent's key: the parent sets them.</summary>
    public bool FromParent(ColumnSchema column) =>
        IsChild(column.Table) && ParentKey(column.Table).ForeignKeyMemberColumns.Cast<MemberColumnSchema>().Any(c => c.Name == column.Name);

    /// <summary>The parent's column a child's column takes its value from.</summary>
    public ColumnSchema ParentColumn(ColumnSchema column)
    {
        var key = ParentKey(column.Table);
        int index = key.ForeignKeyMemberColumns.Cast<MemberColumnSchema>().ToList().FindIndex(c => c.Name == column.Name);
        return Parent(column.Table).Columns[key.PrimaryKeyMemberColumns[index].Name];
    }

    /// <summary>A column the database fills in: an identity, a computed column, a rowversion.</summary>
    public static bool Generated(ColumnSchema column) =>
        Names.IsRowVersion(column) || Names.IsComputed(column) || Identity(column);

    /// <summary>A column the database numbers (an identity): a new object's is 0 until it's saved.</summary>
    public static bool Identity(ColumnSchema column) => Flag(column, "CS_IsIdentity");

    private static bool Flag(ColumnSchema column, string name) =>
        bool.TryParse(Convert.ToString(column.ExtendedProperties[name]?.Value), out bool value) && value;

    /// <summary>A key column the database gives a new row: it numbers it, or has a default for it that it works out (a
    /// sequence's next value, newid()).</summary>
    public bool KeyFromDatabase(ColumnSchema column) =>
        column.IsPrimaryKeyMember && !FromParent(column) && (Identity(column) || !column.IsForeignKeyMember && DatabaseDefault(column));

    /// <summary>A column the object's user sets: not the database's, nor the parent's.</summary>
    public bool Settable(ColumnSchema column) => !Generated(column) && !KeyFromDatabase(column) && !FromParent(column);

    /// <summary>A key column the application sets: it can change until the object's saved.</summary>
    public bool KeySetOnce(ColumnSchema column) => column.IsPrimaryKeyMember && Settable(column);

    /// <summary>A column of a unique key another table refers to: EF Core takes it as an alternate key, which can't be
    /// changed after creation either.</summary>
    public bool AlternateKey(ColumnSchema column) => !column.IsPrimaryKeyMember && Settable(column) && Names.AlternateKey(column, _exclude);

    /// <summary>Whether a column's default is one the database works out (now(), newid()): a new object leaves the column
    /// empty, and the database fills it in.</summary>
    public static bool DatabaseDefault(ColumnSchema column) => !Generated(column) && Names.HasDefault(column) && Default(column) == null;

    /// <summary>A column's default where it's a value (true, 5, "en-US"), as C#: a new object starts with it.</summary>
    public static string Default(ColumnSchema column) => IsList(column) || IsBits(column) ? null : Names.DefaultValue(column);

    /// <summary>The columns a new object has to load a default for: one that isn't what CSLA starts with (0, false, "").</summary>
    public List<ColumnSchema> Defaults(TableSchema table) => Columns(table).Where(c => Settable(c) && Default(c) is string value &&
        (Type(c) == "string" ? value != "\"\"" : Type(c).EndsWith("?") || !Regex.IsMatch(value, @"^(false|(\(\w+\))?-?0(\.0+)?[a-zA-Z]*)$"))).ToList();

    // ---- read-only lists and name/value lists ----

    /// <summary>A read-only list's criteria: a foreign key's columns ("ByCategory", categoryId).</summary>
    public sealed class Criteria
    {
        public TableKeySchema Key;
        public string Name;
        public List<ColumnSchema> Columns;
    }

    /// <summary>A root's read-only list's fetches by a foreign key (all rows is the other), each with its own types.</summary>
    public List<Criteria> ListCriteria(TableSchema table)
    {
        var criteria = new List<Criteria>();
        var signatures = new HashSet<string> { "" };
        var included = Columns(table);
        foreach (TableKeySchema key in ForeignKeys(table))
        {
            var columns = key.ForeignKeyMemberColumns.Cast<MemberColumnSchema>().Select(c => table.Columns[c.Name]).ToList();
            // nor by a key no object has (an inet's): the data portal has no criteria of its type
            if (columns.Any(c => !included.Contains(c) || IsList(c)) || Names.Unkeyable(key.PrimaryKeyTable) != null)
                continue;
            string signature = string.Join(",", columns.Select(ParameterType));
            string name = "By" + Names.Entity(key.PrimaryKeyTable);
            if (table.ForeignKeys.Cast<TableKeySchema>().Count(k => Same(k.PrimaryKeyTable, key.PrimaryKeyTable)) > 1)
                name = "By" + string.Concat(columns.Select(Property));
            if (!signatures.Add(signature))
            {
                Notes.Add($"`{ListName(table)}` has no fetch {name}: another fetch takes the same types ({signature}), and the data portal tells them apart by type.");
                continue;
            }
            criteria.Add(new Criteria { Key = key, Name = name, Columns = columns });
        }
        return criteria;
    }

    /// <summary>Whether a root has a name/value list: another table refers to it (a lookup), by its single-column key,
    /// and it has a column to show.</summary>
    public bool HasNameValueList(TableSchema table) =>
        !IsChild(table) && table.PrimaryKey.MemberColumns.Count == 1 && !IsBytes(Key(table)[0]) && DisplayColumn(table) != null &&
        table.Database.Tables.Cast<TableSchema>().SelectMany(t => t.ForeignKeys.Cast<TableKeySchema>())
            .Any(k => Same(k.PrimaryKeyTable, table) && !(Tables.Any(t => Same(t, k.ForeignKeyTable)) && IsChild(k.ForeignKeyTable) && Same(Parent(k.ForeignKeyTable), table)));

    private static readonly Regex DisplayNames = new("^(name|title|display[_ ]?name|full[_ ]?name|description|user[_ ]?name|login|code|label)$", RegexOptions.IgnoreCase);
    private static readonly Regex FirstNames = new("^(first[_ ]?name|given[_ ]?name|forename)$", RegexOptions.IgnoreCase);
    private static readonly Regex LastNames = new("^(last[_ ]?name|surname|family[_ ]?name)$", RegexOptions.IgnoreCase);

    /// <summary>The column a name/value list shows: a text column called Name, Title, ..., or the first text column.</summary>
    public ColumnSchema DisplayColumn(TableSchema table) => DisplayColumns(table).FirstOrDefault();

    /// <summary>The columns a row is shown by: DisplayColumn, or its first and last name.</summary>
    public List<ColumnSchema> DisplayColumns(TableSchema table)
    {
        var text = Columns(table).Where(c => !c.IsPrimaryKeyMember && Names.Type(c).TrimEnd('?') == "string").ToList();
        if (text.FirstOrDefault(c => DisplayNames.IsMatch(c.Name)) is ColumnSchema named)
            return new List<ColumnSchema> { named };
        if (text.FirstOrDefault(c => FirstNames.IsMatch(c.Name)) is ColumnSchema first && text.FirstOrDefault(c => LastNames.IsMatch(c.Name)) is ColumnSchema last)
            return new List<ColumnSchema> { first, last };
        return text.Take(1).ToList();
    }

    /// <summary>Those columns' names: Name, or FirstName and LastName.</summary>
    public string DisplayName(TableSchema table) => And(DisplayColumns(table).Select(c => c.Name));

    // ---- names ----

    /// <summary>The editable object: the entity's name (Orders: Order), with Entity after it where the objects' code or
    /// the pages use that name for something else (Program: ProgramEntity; the entity is Program all the same).</summary>
    public static string Class(TableSchema table) => ClassNames.GetValue(table.Database.Tables, tables =>
    {
        var entities = new HashSet<string>(tables.Cast<TableSchema>().Select(Names.Entity), StringComparer.OrdinalIgnoreCase);
        return tables.Cast<TableSchema>().ToDictionary(t => (t.Owner, t.Name), t =>
        {
            string name = Names.Entity(t);
            if (!Used.Contains(name) && !t.Columns.Cast<ColumnSchema>().Any(c => name == Names.Property(c) + "Property"))
                return name;
            string other = name + "Entity";
            for (int i = 2; !entities.Add(other); i++)
                other = name + "Entity" + i;
            return other;
        });
    })[(table.Owner, table.Name)];

    private static readonly ConditionalWeakTable<TableSchemaCollection, Dictionary<(string, string), string>> ClassNames = new();

    // What an object's types can't be named, found by building one for each name the objects' code, the pages and the web
    // app's shell see: the object's own methods and files, and types they use (attributes, components, the shell's own).
    // Only those: a name that builds is kept.
    private static readonly HashSet<string> Used = new()
    {
        "Create", "Delete", "DeleteSelf", "Fetch", "Insert", "Load", "OnCreated", "OnFetched", "OnSaved", "OnSaving", "ToDto", "Update", "Dal", "Csla",
        "Program",
        "ActivatorUtilities", "ActivatorUtilitiesConstructorAttribute", "ActivityTrackingOptions", "AllowCookieRedirectAttribute", "AntiforgeryStateProvider",
        "AntiforgeryToken", "App", "ApplicationBuilder", "AsParametersAttribute", "AsyncServiceScope", "AttributeTargets", "AuthenticationState",
        "AuthenticationStateChangedHandler", "AuthorizationActions", "AuthorizeRouteView", "AuthorizeView", "AuthorizeViewCore", "BackgroundService",
        "BackgroundServiceExceptionBehavior", "BadHttpRequestException", "Base64FormattingOptions", "BindAttributes", "BindElementAttribute",
        "BindInputElementAttribute", "BinderOptions", "BindingAddress", "Breadcrumbs", "CallType", "CascadingAuthenticationState",
        "CascadingParameterAttribute", "CascadingParameterAttributeBase", "CascadingParameterInfo", "CascadingTypeParameterAttribute",
        "ChainedConfigurationProvider", "ChainedConfigurationSource", "ChoiceField", "Claim", "ClaimsIdentity", "ClaimsPrincipal", "CommandPalette",
        "ComponentEndpointConventionBuilder", "CompositeEndpointDataSource", "ConfigurationBinder", "ConfigurationBuilder", "ConfigurationDebugViewContext",
        "ConfigurationKeyNameAttribute", "ConfigurationManager", "ConfigurationPath", "ConfigurationProvider", "ConfigurationReloadToken",
        "ConfigurationRoot", "ConfigureAwaitOptions", "ConfigureHostBuilder", "ConfigureWebHostBuilder", "ConfirmHost", "Confirmation", "Confirmations",
        "ConnectionEndpointRouteBuilder", "ConsoleLifetimeOptions", "ConsoleModifiers", "ControllerActionEndpointConventionBuilder", "CookieBuilder",
        "CookieOptions", "CookiePolicyOptions", "Counts", "CreateAttribute", "CreateChildAttribute", "CultureInfo", "DataAnnotationsValidator",
        "DataPortalChildOperationAttribute", "DataPortalException", "DataPortalOperationAttribute", "DataPortalOperations",
        "DataPortalServerResourceAttribute", "DataPortalServerRoutingTagAttribute", "DataTransfer", "DataTransferItem", "DateField",
        "DefaultEndpointDataSource", "DefaultEndpointFilterInvocationContext", "DefaultFilesOptions", "DefaultHttpContext", "DefaultHttpContextFactory",
        "DefaultServiceProviderFactory", "DelegateStartup", "DeleteAttribute", "DeleteSelfAttribute", "DeleteSelfChildAttribute", "DemoUser", "DemoUsers",
        "DeveloperExceptionPageOptions", "DirectoryBrowserOptions", "DisableHttpMetricsAttribute", "DisplayAttribute", "DoNotSerializeAttribute",
        "DotNetObjectReference", "DotNetStreamReference", "DriveInfo", "DriveNotFoundException", "DynamicComponent", "EditContext", "EditContextProperties",
        "EditForm", "Editor", "EditorRequiredAttribute", "ElementReference", "ElementReferenceContext", "EndpointDataSource", "EndpointDescriptionAttribute",
        "EndpointFilterDelegate", "EndpointFilterFactoryContext", "EndpointFilterInvocationContext", "EndpointGroupNameAttribute",
        "EndpointMetadataCollection", "EndpointNameAttribute", "EnumerableExecutor", "EnumerationOptions", "EnvironmentName", "Environments",
        "ErrorBoundaryBase", "ErrorEventHandler", "EventArgs", "EventCallbackFactory", "EventHandlerAttribute", "EventHandlers", "EventId",
        "ExceptionHandlerOptions", "ExcludeFromDescriptionAttribute", "ExecuteAttribute", "ExecuteChildAttribute", "FetchAttribute", "FetchChildAttribute",
        "FieldBase", "FieldCssClassProvider", "FieldFrame", "FieldIdentifier", "FileAttributes", "FileConfigurationProvider", "FileLoadExceptionContext",
        "FileOptions", "FileServerOptions", "FileStreamOptions", "FileSystemWatcher", "FocusOnNavigate", "FormCollection", "FormFile", "FormMappingScope",
        "FormSection", "Formats", "ForwardedHeadersOptions", "FragmentString", "FromKeyedServicesAttribute", "GCNotificationStatus",
        "GenericUriParserOptions", "HeadContent", "HostAbortedException", "HostApplicationBuilder", "HostApplicationBuilderSettings", "HostAttribute",
        "HostBuilder", "HostDefaults", "HostOptions", "HostString", "HtmlRenderer", "HttpContextAccessor", "HttpMethodOverrideOptions", "HttpMethods",
        "HttpProtocol", "HttpRequest", "HttpRequestOptions", "HttpResponse", "HttpValidationProblemDetails", "HubEndpointConventionBuilder",
        "IApplicationBuilder", "IApplicationLifetime", "IBusinessBase", "IChildDataPortal", "IChildDataPortalFactory", "IComponent", "IComponentActivator",
        "IConfiguration", "IConfigurationBuilder", "IConfigurationManager", "IConfigurationProvider", "IConfigurationRoot", "IConfigurationSection",
        "IConfigurationSource", "IContainsDeletedList", "IContentTypeHttpResult", "IDataPortal", "IDataPortalFactory", "IDataPortalResult", "IEditor",
        "IEditorPage", "IEndpointConventionBuilder", "IEndpointFilter", "IErrorBoundaryLogger", "IExternalScopeProvider", "IFileHttpResult",
        "IFormCollection", "IFormFile", "IFormFileCollection", "IHandleEvent", "IHeaderDictionary", "IHealthChecksBuilder", "IHostApplicationBuilder",
        "IHostApplicationLifetime", "IHostBuilder", "IHostEnvironmentAuthenticationStateProvider", "IHostLifetime", "IHostedLifecycleService",
        "IHostingEnvironment", "IHostingStartup", "IHttpClientFactory", "IHttpContextAccessor", "IHttpContextFactory", "IHubEndpointConventionBuilder",
        "IISOptions", "IInlineConstraintResolver", "IJSComponentConfiguration", "IJSInProcessRuntime", "IJSObjectReference", "IJSStreamReference",
        "IKeyedServiceProvider", "ILogger", "ILoggerFactory", "IMiddleware", "IMiddlewareFactory", "IMvcBuilder", "IMvcCoreBuilder", "INamedRouter",
        "INavigationInterception", "IOrderedQueryable", "IOutboundParameterTransformer", "IParameterPolicy", "IPersistentComponentStateStore",
        "IProblemDetailsService", "IProblemDetailsWriter", "IPropertyInfo", "IQueryCollection", "IQueryProvider", "IQueryable", "IRazorComponentsBuilder",
        "IRequestCookieCollection", "IResponseCookies", "IResult", "IRouteBuilder", "IRouteConstraint", "IRouteHandler", "IRouter", "IRoutingFeature",
        "IScrollToLocationHash", "IServerSideBlazorBuilder", "IServiceCollection", "IServiceProviderIsService", "IServiceScope", "IServiceScopeFactory",
        "ISession", "ISocketsHttpHandlerBuilder", "IStartup", "IStartupConfigureServicesFilter", "ISupportExternalScope", "ISupportRequiredService",
        "IWebHostBuilder", "IWebHostEnvironment", "Icon", "ImportMapDefinition", "InjectAttribute", "InlineRouteParameterParser", "InputCheckbox",
        "InputDateType", "InputHidden", "InputText", "InputTextArea", "InsertAttribute", "InsertChildAttribute", "InteractiveAutoRenderMode",
        "InteractiveServerRenderMode", "InteractiveWebAssemblyRenderMode", "InternalBufferOverflowException", "Issue", "JSCallResultType",
        "JSComponentConfigurationStore", "JSDisconnectedException", "JSException", "JSInProcessRuntime", "JSInvokableAttribute", "JSRuntime", "JsonContent",
        "KeyField", "KeyText", "LayoutAttribute", "LayoutView", "LinkGenerator", "LinkOptions", "LinkParser", "LinqObservableCollectionExtension",
        "ListColumns", "ListField", "LocationChangeException", "LocationChangingContext", "LogDefineOptions", "LogLevel", "LoggerExternalScopeProvider",
        "LoggerFactory", "LoggerFactoryOptions", "LoggerFilterOptions", "LoggerMessage", "LoggerMessageAttribute", "LookupField", "LookupPicker",
        "MainLayout", "MatcherPolicy", "MethodInfo", "Microsoft", "MiddlewareFactory", "MutexAcl", "NamedWaitHandleOptions", "NavLink", "NavLinkMatch",
        "NavigationException", "NavigationLock", "NavigationOptions", "NotUndoableAttribute", "NotifyFilters", "NumberField",
        "ObjectAuthorizationRulesAttribute", "ObjectFactory", "PageActionEndpointConventionBuilder", "PageTitle", "Palette", "Parallel", "ParallelEnumerable",
        "ParallelLoopResult", "ParallelLoopState", "ParallelMergeOptions", "ParallelOptions", "ParameterAttribute", "ParameterPolicyFactory",
        "ParameterValue", "ParameterView", "PersistedStateSerializationMode", "PersistentComponentState", "PersistentStateAttribute", "Problem",
        "ProblemDetailsContext", "ProblemDetailsOptions", "ProviderAliasAttribute", "QueryCollection", "QueryString", "RangeAttribute",
        "RazorComponentsEndpointConventionBuilder", "ReadOnlyField", "ReconnectModal", "RelationshipTypes", "RemoteBrowserFileStreamOptions",
        "RenamedEventHandler", "RenderFragment", "RenderHandle", "RenderModeAttribute", "RendererInfo", "RequestDelegate", "RequestDelegateFactory",
        "RequestDelegateFactoryOptions", "RequestDelegateResult", "RequestLocalizationOptions", "RequiredAttribute", "ResourceAssetCollection",
        "ResourceAssetProperty", "ResourcePreloader", "RestoreBehavior", "RestoreOptions", "RestoringComponentStateSubscription", "Results", "RootPage",
        "RouteBase", "RouteBuilder", "RouteCollection", "RouteConstraintBuilder", "RouteConstraintMatcher", "RouteContext", "RouteDirection", "RouteEndpoint",
        "RouteEndpointBuilder", "RouteGroupContext", "RouteHandler", "RouteHandlerOptions", "RouteHandlerServices", "RouteOptions",
        "RouteValueEqualityComparer", "RouteValuesAddress", "RouteView", "Router", "RouterMiddleware", "Routes", "RoutingFeature", "RuleSeverity",
        "RunLocalAttribute", "SameSiteMode", "SaveRefusal", "SectionContent", "SectionOutlet", "SemaphoreAcl", "SendFileFallback", "SequencePosition",
        "ServiceCollection", "ServiceDescriptor", "ServiceKeyAttribute", "ServiceKeyLookupMode", "ServiceProvider", "ServiceProviderOptions",
        "SessionOptions", "Sidebar", "SmartDate", "Stat", "StaticFileOptions", "StatusCodePagesOptions", "StatusCodes", "StreamConfigurationProvider",
        "StreamConfigurationSource", "StreamResponseBodyFeature", "StringLengthAttribute", "StringSplitOptions", "SupplyParameterFromFormAttribute",
        "SwitchField", "System", "TagsAttribute", "TaskContinuationOptions", "TaskCreationOptions", "TaskStatus", "TextField", "ThemeSwitch", "Toast",
        "ToastHost", "ToastKind", "Toasts", "TouchPoint", "TransactionIsolationLevel", "TransactionalAttribute", "TransactionalTypes", "TypedResults",
        "UpdateAttribute", "UpdateChildAttribute", "UriComponents", "UriCreationOptions", "UriTypeConverter", "Url", "UserMenu", "Utilities",
        "ValidatableTypeAttribute", "ValidationMessageStore", "ValidationSummary", "ValueKind", "VirtualPathContext", "WatcherChangeTypes",
        "WebApplicationBuilder", "WebApplicationOptions", "WebElementReferenceContext", "WebHostBuilderContext", "WebHostBuilderOptions", "WebHostDefaults",
        "WebSocketAcceptContext", "WebSocketManager", "WebSocketOptions", "WelcomePageOptions",
    };

    /// <summary>A child's list: plural (LineItem: LineItems).</summary>
    public static string ChildList(TableSchema table) =>
        GiveWay(table, Names.Set(table) != Names.Entity(table) ? Names.Set(table) : Names.Entity(table) + "Collection", Names.Entity(table) + "Collection");

    /// <summary>The parent's property that holds a child's list: the entity's navigation back, or the list's name where
    /// that's singular (a Plural-Overrides entry that keeps a word as it is, as "status" is).</summary>
    public string ChildListProperty(TableSchema table) =>
        Names.Inverse(ParentKey(table), _exclude) == Names.Entity(table) ? ChildList(table) : Names.Inverse(ParentKey(table), _exclude);

    // The names of the types each object has (OrderInfo, OrderList, OrderDto, ...) give way to a table's: a ProductInfo
    // table's object is ProductInfo, and Product's read-only object is ProductReadOnlyInfo. A name taken twice would be
    // one file written twice, and a type the other's code can't tell from its own.
    public static string InfoName(TableSchema table) => GiveWay(table, Class(table) + "Info", Class(table) + "ReadOnlyInfo");
    public static string ListName(TableSchema table) => GiveWay(table, Class(table) + "List", Class(table) + "ReadOnlyList");
    public static string CountName(TableSchema table) => GiveWay(table, ListName(table) + "Count", Class(table) + "RowCount");
    public static string NameValueListName(TableSchema table) => // (a SettingNameValue's list is SettingNameValueList)
        ClassesOf(table.Database).Contains(Class(table) + "NameValue") ? Class(table) + "Lookup" : GiveWay(table, Class(table) + "NameValueList", Class(table) + "Lookup");
    public static string Dto(TableSchema table) => GiveWay(table, Class(table) + "Dto", Class(table) + "RowDto");
    public static string DalInterface(TableSchema table) => GiveWay(table, "I" + Class(table) + "Dal", "I" + Class(table) + "DataAccess");
    public static string Dal(TableSchema table) => // (IPhone's isn't IPhoneDal next to a Phone: that's the interface of Phone's)
        Class(table)[0] == 'I' && ClassesOf(table.Database).Contains(Class(table).Substring(1)) ? Class(table) + "EfDal" : GiveWay(table, Class(table) + "Dal", Class(table) + "EfDal");

    /// <summary>Why a type isn't named as usual, for a warning: the name is another table's, or one the code uses.</summary>
    public static string WhyNot(TableSchema table, string name) => ClassesOf(table.Database).Contains(name) ? "another table's" : "a type the generated code uses";

    /// <summary>A type's name, or another where a table's class (its entity's) has it, or the generated code uses it for
    /// something else (Culture's CultureInfo): that wins.</summary>
    public static string GiveWay(TableSchema table, string name, string instead)
    {
        var classes = ClassesOf(table.Database);
        if (name == Class(table) || !classes.Contains(name) && !Used.Contains(name))
            return name;
        string other = instead;
        for (int i = 2; classes.Contains(other); i++)
            other = instead + i;
        return other;
    }

    private static HashSet<string> ClassesOf(DatabaseSchema database) =>
        Classes.GetValue(database.Tables, tables => new HashSet<string>(tables.Cast<TableSchema>().Select(Class)));

    private static readonly ConditionalWeakTable<TableSchemaCollection, HashSet<string>> Classes = new();

    // CSLA's own members, and the generated object's methods, which a property can't be
    private static readonly HashSet<string> Reserved = new()
    {
        "AcceptChanges", "AcceptChangesComplete", "AcceptingChanges", "AddBusinessRules", "AddEventHooks",
        "AddObjectAuthorizationRules", "ApplicationContext", "ApplyEdit", "BeginEdit", "BindingEdit",
        "BrokenRulesCollection", "BusinessRules", "BusyChanged", "BypassPropertyChecks", "CancelEdit", "CanExecuteMethod",
        "CanReadProperty", "CanWriteProperty", "CheckObjectRules", "CheckPropertyRules", "ChildChanged", "Clone",
        "CopyingState", "CopyState", "CopyStateComplete", "Count", "Create", "CreateChild", "Delete", "DeletedList",
        "DeleteSelf", "DeleteSelfChild", "Deserialized", "EditChildComplete", "EditLevel", "Fetch", "FetchChild",
        "FieldManager", "GetBrokenRules", "GetClone", "GetIdValue", "GetProperty", "GetPropertyConvert", "Identity",
        "Initialize", "Insert", "InsertChild", "IsBusy", "IsChild", "IsDeleted", "IsDirty", "IsNew", "IsPropertyBusy",
        "IsReadOnly", "IsSavable", "IsSelfBusy", "IsSelfDirty", "IsSelfValid", "IsValid", "Item", "Load", "LoadProperty",
        "LoadPropertyAsync", "LoadPropertyConvert", "MarkAsChild", "MarkBusy", "MarkClean", "MarkDeleted", "MarkDirty",
        "MarkIdle", "MarkNew", "MarkOld", "OnAddBusinessRules", "OnChildChanged", "OnCreated", "OnFetched",
        "OnPropertyChanged", "OnPropertyChanging", "OnSaved", "OnSaving", "Parent", "PropertyChanged", "PropertyChanging",
        "PropertyHasChanged", "PropertyIsLoading", "ReadProperty", "ReadPropertyConvert", "ReferenceEquals",
        "RegisterMethod", "RegisterProperty", "RemoveEventHooks", "Save", "SaveAndMergeAsync", "SaveAsync", "Saved",
        "SetParent", "SetProperty", "SetPropertyConvert", "ToDto", "UndoChanges", "UndoChangesComplete", "UndoingChanges",
        "UnhandledAsyncException", "Update", "UpdateChild", "ValidationComplete", "WaitForIdle",
    };

    /// <summary>A column's property: the entity's (Names.Property), with Value after a name CSLA has (Save: SaveValue).</summary>
    public static string Property(ColumnSchema column)
    {
        string name = Names.Property(column);
        if (!Reserved.Contains(name))
            return name;
        string value = name + "Value";
        for (int i = 2; column.Table.Columns.Cast<ColumnSchema>().Any(c => Names.Property(c) == value); i++)
            value = name + "Value" + i;
        return value;
    }

    /// <summary>A property's PropertyInfo: OrderIdProperty.</summary>
    public static string Info(ColumnSchema column) => Property(column) + "Property";

    /// <summary>A property's type: the entity's, but a text column's is a string either way (CSLA's default is "",
    /// for data binding; "" saves as null where the column takes it), and bytes may be null. An array (PostgreSQL's
    /// text[], int[]) is a read-only list, never null (CSLA keeps it as a MobileList, which its n-level undo can copy; an
    /// array it can't); and a bit string (bit(8)), a string of 0s and 1s.</summary>
    public static string Type(ColumnSchema column)
    {
        if (IsList(column))
            return "IReadOnlyList<" + ElementType(column) + ">";
        if (IsBits(column))
            return "string";
        string type = DtoType(column);
        return type == "string?" ? "string" : type == "byte[]" ? "byte[]?" : type;
    }

    /// <summary>Whether a new object has no value for a column until it's chosen: a foreign key's that can't be null, a
    /// number, a date or a GUID. Its 0 would be a customer nobody chose, so the property may be null, and has to be set.</summary>
    public bool Chosen(ColumnSchema column) =>
        column.IsForeignKeyMember && Settable(column) && !column.AllowDBNull && !DatabaseDefault(column) && Default(column) == null &&
        Names.ClrType(column) is { IsValueType: true } type && type != typeof(bool) && !IsBits(column);

    /// <summary>An editable object's property's type: Type, that may be null until it's chosen (Chosen).</summary>
    public string EditType(ColumnSchema column) => Type(column) + (Chosen(column) ? "?" : "");

    /// <summary>The value of an editable object's property (order.CustomerId) that's been set, as the DTO has it.</summary>
    public string Set(ColumnSchema column, string value) => value + (Chosen(column) ? ".GetValueOrDefault()" : "");

    /// <summary>An editable object's key's value, for the data portal's operations.</summary>
    public string ReadKey(ColumnSchema column) => Set(column, Read(column)) + (IsBytes(column) ? "!" : "");

    /// <summary>Bytes: a binary, varbinary or bytea column.</summary>
    public static bool IsBytes(ColumnSchema column) => ParameterType(column) == "byte[]";

    /// <summary>Whether the pages have an input for a GUID or bytes: a key's column, its own or a foreign key's.</summary>
    public static bool KeyInput(ColumnSchema column) =>
        (column.IsPrimaryKeyMember || column.IsForeignKeyMember) && ParameterType(column) is ("Guid" or "byte[]");

    /// <summary>A GUID key the application sets: a new object starts with a new one.</summary>
    public bool NewGuid(ColumnSchema column) => KeySetOnce(column) && !column.IsForeignKeyMember && ParameterType(column) == "Guid" && Default(column) == null;

    // CSLA's analyzer (CSLA0010) knows fewer types than its serializer: these are its serializer's too.
    private static readonly HashSet<string> UnknownToAnalyzer = new() { "DateOnly", "TimeOnly", "TimeSpan", "DateTimeOffset", "byte[]" };

    /// <summary>Whether a data portal operation takes one of the columns' types CSLA's analyzer doesn't know.</summary>
    public static bool AnalyzerWarns(IEnumerable<ColumnSchema> columns) => columns.Any(c => UnknownToAnalyzer.Contains(ParameterType(c)));

    /// <summary>The PropertyInfo's type: the property's, but a list's is CSLA's MobileList.</summary>
    public static string FieldType(ColumnSchema column) => IsList(column) ? "Csla.Core.MobileList<" + ElementType(column) + ">" : Type(column);

    /// <summary>A property's value as its field has it: a list's as a MobileList.</summary>
    public static string ToField(ColumnSchema column, string value) => IsList(column) ? "new " + FieldType(column) + "(" + value + ")" : value;

    /// <summary>An array column (PostgreSQL's), but bytes.</summary>
    public static bool IsList(ColumnSchema column) =>
        column.GetClrType(TypeMapping.Modern) is { IsArray: true } type && type != typeof(byte[]);

    /// <summary>A bit string of more than one bit (PostgreSQL's bit(8), varbit): EF Core's BitArray.</summary>
    public static bool IsBits(ColumnSchema column) => column.GetClrType(TypeMapping.Modern) == typeof(System.Collections.BitArray);

    /// <summary>An array's item type: string, int, ...</summary>
    public static string ElementType(ColumnSchema column)
    {
        string type = Names.Type(column).TrimEnd('?');
        return type.EndsWith("[]") ? type.Substring(0, type.Length - 2) : type;
    }

    /// <summary>What GetProperty and ReadProperty need after them: "!" for a string or a list (CSLA's P? is never null
    /// for one).</summary>
    public static string NotNull(ColumnSchema column) => Type(column) == "string" || IsList(column) ? "!" : "";

    /// <summary>ReadProperty(OrderIdProperty), for the data portal's operations (no authorization rule hides it).</summary>
    public static string Read(ColumnSchema column) => "ReadProperty(" + Info(column) + ")" + NotNull(column);

    /// <summary>A DTO can leave an expression to the database on insert, even when the column isn't nullable.</summary>
    public static string DtoType(ColumnSchema column) => Names.Type(column) + (Names.NeedsBackingField(column) ? "?" : "");

    /// <summary>A criteria parameter's type: the column's, never null.</summary>
    public static string ParameterType(ColumnSchema column) => Names.Type(column).TrimEnd('?');

    /// <summary>A column's parameter: its property in camel case (OrderId: orderId).</summary>
    public static string Parameter(ColumnSchema column)
    {
        string name = Property(column);
        name = char.ToLowerInvariant(name[0]) + name.Substring(1);
        return Keywords.Contains(name) ? "@" + name : Locals.Contains(name) ? name + "Value" : name;
    }

    // what the generated methods call their own parameters and variables
    private static readonly HashSet<string> Locals = new()
        { "dal", "data", "db", "e", "entity", "model", "parent", "portal", "row", "rows", "transaction", "transactions" };

    /// <summary>Parameters for columns: "long orderId, int lineNum".</summary>
    public static string Parameters(IEnumerable<ColumnSchema> columns) => string.Join(", ", columns.Select(c => ParameterType(c) + " " + Parameter(c)));

    /// <summary>Arguments for columns: "orderId, lineNum".</summary>
    public static string Arguments(IEnumerable<ColumnSchema> columns) => string.Join(", ", columns.Select(Parameter));

    /// <summary>A property's display name: its words, as FullStack labels it (NameWords.Label: ShipAddr1 is "Ship
    /// address 1", UniqueID "Unique ID", IsVip "VIP"; listprice too: "List price").</summary>
    public static string Friendly(ColumnSchema column) => NameWords.Label(column);

    /// <summary>A property's attributes: its display name, and the rules its column gives (Required, StringLength,
    /// Range for a decimal's precision). CSLA makes rules of them.</summary>
    public List<string> Attributes(ColumnSchema column)
    {
        var attributes = new List<string> { $"Display(Name = \"{Friendly(column)}\")" };
        if (!Settable(column))
            return attributes;
        string type = Names.Type(column).TrimEnd('?');
        bool required = !column.AllowDBNull && !DatabaseDefault(column); // the database fills in one it has a default for
        if (IsBits(column))
        {
            // bit(8) takes 8 of them, varbit(8) up to 8
            string count = column.NativeType == "bit" ? "{" + Math.Max(1, column.Size) + "}" : column.Size > 0 ? "{0," + column.Size + "}" : "*";
            string what = column.NativeType == "bit" ? Math.Max(1, column.Size) + " bits" : column.Size > 0 ? "up to " + column.Size + " bits" : "bits";
            if (required)
                attributes.Add("Required");
            attributes.Add($"RegularExpression(\"^([01]{count})?$\", ErrorMessage = \"{{0}} is {what}: 0s and 1s.\")");
            return attributes;
        }
        if (required && (type == "string" || Chosen(column) || type == "byte[]" && KeyInput(column)))
            attributes.Add("Required");
        if (type == "string" && column.Size > 0 && column.Size < 1_000_000)
            attributes.Add($"StringLength({column.Size})");
        if (type == "decimal" && column.Precision > 0 && column.Precision <= 28 && column.Scale >= 0 && column.Scale < column.Precision)
        {
            string max = new string('9', column.Precision - column.Scale) + (column.Scale > 0 ? "." + new string('9', column.Scale) : "");
            attributes.Add($"Range(typeof(decimal), \"-{max}\", \"{max}\", ParseLimitsInInvariantCulture = true)");
        }
        // a date that's needed isn't 0001-01-01, what it is until it's set; and SQL Server's datetime starts at 1753
        if (type is "DateTime" or "DateTimeOffset" or "DateOnly" && (required || column.AllowDBNull))
        {
            var (from, to, years) = column.NativeType.ToLowerInvariant() switch
            {
                "datetime" when Names.Dialect(column.Table.Database) == "SqlServer" => ("1753-01-01", "9999-12-31T23:59:59.997", "from 1753 on"),
                "smalldatetime" => ("1900-01-01", "2079-06-06T23:59:00", "from 1900 to 2079"),
                _ => ("0001-01-02", type == "DateOnly" ? "9999-12-31" : type == "DateTimeOffset" ? "9999-12-31T23:59:59Z" : "9999-12-31T23:59:59", "") /* Z: read as local time, it's past the last moment west of UTC */,
            };
            if (required && !Chosen(column) || years.Length > 0)
                attributes.Add($"Range(typeof({type}), \"{from}\", \"{to}\", ParseLimitsInInvariantCulture = true, ErrorMessage = \"{{0}} is " +
                    (required ? "required" + (years.Length > 0 ? ", " + years : "") : "a date " + years) + ".\")");
        }
        return attributes;
    }

    /// <summary>What a DTO's property is given from the object: a text column that takes null gets null for "", and a
    /// list or bit string that does, null for none; a list is an array, a bit string a BitArray.</summary>
    public static string ToDto(ColumnSchema column, string value)
    {
        string type = Names.Type(column);
        if (IsList(column))
            return column.AllowDBNull ? $"{value}.Count == 0 ? null : {value}.ToArray()" : $"{value}.ToArray()";
        if (IsBits(column))
            return (column.AllowDBNull ? $"{value} is \"\" ? null : " : "") + $"new System.Collections.BitArray({value}.Select(bit => bit == '1').ToArray())";
        if (type == "string?" && Default(column) == "\"\"")
            return $"{value} is null or \"\" ? (IsNew ? \"\" : null) : {value}";
        if (type == "string?")
            return $"{value} is \"\" ? null : {value}";
        if (type == "byte[]")
            return $"{value} ?? []";
        return value;
    }

    /// <summary>What a property loads from a DTO's: "" for a text column's null, no items for a list's, and a bit
    /// string's 0s and 1s.</summary>
    public static string FromDto(ColumnSchema column, string value)
    {
        if (IsList(column))
            return column.AllowDBNull ? value + " ?? []" : value;
        if (IsBits(column))
            return (column.AllowDBNull ? $"{value} is null ? \"\" : " : "") + $"string.Concat({value}.Cast<bool>().Select(bit => bit ? '1' : '0'))";
        return Names.Type(column) == "string?" ? value + " ?? \"\"" : value;
    }

    private static readonly HashSet<string> Keywords = new()
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while",
    };

    /// <summary>A name's possessive: Orders', Order's.</summary>
    public static string Possessive(string name) => name.EndsWith("s") ? name + "'" : name + "'s";

    // A name with its article: an Employee, a Category; a User, a Unit, as they're said
    private static string A(string name) => (Regex.IsMatch(name, "^([aeio]|u(?!ni|s[aeiu]|til))", RegexOptions.IgnoreCase) ? "an " : "a ") + name;

    /// <summary>A sentence's list: "A", "A and B", "A, B and C".</summary>
    public static string And(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count <= 1 ? string.Concat(list) : string.Join(", ", list.Take(list.Count - 1)) + " and " + list[list.Count - 1];
    }

    /// <summary>The code's comment for a table: "main.Orders" without SQLite's main.</summary>
    public static string Source(TableSchema table) => string.IsNullOrEmpty(Names.Schema(table)) ? table.Name : Names.Schema(table) + "." + table.Name;

    /// <summary>A C# string literal.</summary>
    public static string Literal(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>The name of the DI method: AddPetShopDal (the namespace without its dots).</summary>
    public static string ServicesName(string ns) => string.Concat(ns.Split('.').Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p.Substring(1)));
}
