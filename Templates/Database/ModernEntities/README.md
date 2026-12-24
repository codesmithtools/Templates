# Modern entities: EF Core, nullable

EF Core entities and a `DbContext` for a database. An entity and its configuration per table, and the `DbContext`,
from the database's schema.

Databases: any `cs` reads (SQL Server, SQLite, PostgreSQL, MySQL, Oracle, and SQL scripts). The entities are EF
Core's, for its provider for that database (`UseSqlServer`, `UseNpgsql`, `UseMySQL`, `UseOracle`, `UseSqlite`).

- Entities are `partial` classes with `get; set;` properties: nullable reference types, `required` where a row must
  set a value, a navigation to each row a foreign key refers to, and a collection of the rows that refer to it (or one
  navigation, where a row can have one at most: the foreign key is its table's key, or unique). A table's and its
  columns' descriptions are the comments.
- Names are .NET's: `order_id` is `OrderId` (with `HasColumnName("order_id")`), `Orders` is `Order` in a `DbSet` named
  `Orders`, and a table name that two schemas have gets its schema in front. A table named like a type the generated
  code uses (`Task`, `Guid`, `File`, `Type`) gets `Entity` after it: `TaskEntity`, in a `DbSet` named `Tasks`. Two
  tables whose names come out the same get a number (`FooBar` next to `Foo_Bar`: `FooBar` and `FooBar2`), always the
  same table the same one.
- Several keys to one table are named for their columns, both ways: `CreatedById`'s navigation is `CreatedBy` and the
  rows that refer back `TicketCreatedBies`; `AssignedTo`, whose column has the name, is `AssignedToNavigation` and
  `TicketAssignedToNavigations`.
- A foreign key's property has the type of the key it refers to (an SQLite `integer` key is a `long`, and so are the
  columns that refer to it), to the end of the chain where that key refers to another.
- A column with no .NET type (SQL Server's `geography`, `geometry`, `hierarchyid` or `sql_variant`, PostgreSQL's `point`
  or a range) has no property, but a comment where it would be: EF Core can't map an `object`, and the whole model
  would fail (its scaffolding leaves such columns out too). Map one in a partial class of your own (with
  `Microsoft.SqlServer.Types` or NetTopologySuite, say).
- Each entity's configuration (an `IEntityTypeConfiguration<T>`) maps it to its table (with its schema, unless
  that's the database's own default, `dbo` in SQL Server and `public` in PostgreSQL, and no other schema has a table or view of
  that name), its key (composite keys too, in the key's order, which `Find` takes its values in; `HasNoKey` without
  one), its relationships
  (`HasPrincipalKey` for one to a unique key that isn't the primary key), a key the application numbers
  (`ValueGeneratedNever`), its indexes and unique constraints, a rowversion and a `jsonb` column. The context applies
  them all.
- What a value needs to be kept as it is: a decimal's precision (`HasPrecision(18, 4)`; EF Core would round to two
  places), `money`, a string's length, and whether it's Unicode or of a fixed length.
- A key the database gives (an identity of any type, a sequence's next value, `newsequentialid()`) is left to it.
- Deleting a row whose key the database doesn't cascade (`NO ACTION`) is refused while rows refer to it: EF Core on its
  own would delete those too, where they can't be without it. What the database cascades, EF Core cascades.
- SQL Server's triggers (`HasTrigger`: without it every save to such a table fails) and temporal tables (`IsTemporal`:
  `TemporalAsOf` and the rest work; the period's columns are shadow properties, `EF.Property<DateTime>(e, "ValidFrom")`,
  and the history table has no entity of its own). They're known where the schema has them: a database or a snapshot.
- What a database's EF Core provider can't take as it is, the configuration maps, as EF Core's scaffolding does:
  - PostgreSQL: `timestamp` (Npgsql's `DateTime` is `timestamptz`), `bit(n)` and an enum get their column types. An
    enum is a `string` whose parameters get its type (`StoreTypeStringMapping`, in the context's file). `timestamptz`
    is written as UTC (a local time is made UTC; one of no kind is taken as UTC), and `bit(1)` is a `bool`.
    The entity uses `NpgsqlTypes.NpgsqlInet` for `inet` to keep network prefixes such as `/24`. An `inet[]` is a
    `NpgsqlInet?[]` because PostgreSQL allows nulls in the list.
  - MySQL: `DATE` and `TIME` are `DateOnly` and `TimeOnly`, through converters (MySql.EntityFrameworkCore reads
    `DateTime` and `TimeSpan`).
  - A column's default is `HasDefaultValue(5)` for a literal of the property's type, and `HasDefaultValueSql("now()")`
    for expressions. New entities start with recognized scalar literals. EF uses the same value as the sentinel
    for value types and nullable properties, so assigning `false`, `0` or an allowed `null` can override a default.
    Where a non-nullable value type has a database expression, a nullable backing field distinguishes an explicit
    zero from a property left unset. Database-generated keys stay with the database.
- A table's key to itself is named for its column, as EF Core's scaffolding names it: `ParentId`'s navigation is
  `Parent`, and the rows that refer to one are `InverseParent`.
- A configuration's class gives way to a table's entity of its name: next to a `ProductConfiguration` table, `Product`'s
  is `ProductEntityConfiguration`.
- `Exclude` leaves tables out: no entity, configuration or `DbSet`, and no navigation to them. The default is
  `sysdiagrams, __EFMigrationsHistory`, as EF Core's scaffolding leaves those out too.
- The partial classes take your own members, `ConfigurePartial` an entity's own mapping and `OnModelCreatingPartial`
  the model's, without editing generated code.

| File | What it is |
| --- | --- |
| `Entities.cst` | The master: renders `Entity.cst` and `Configuration.cst` for each table and `Context.cst` once, into `OutputDirectory`. |
| `Entity.cst` | One table's class. Types come from `column.GetCSharpTypeName()` (`DateOnly`, `int?`, `string?`). |
| `Configuration.cst` | One table's `IEntityTypeConfiguration<T>`: its table, key, columns and relationships. |
| `Context.cst` | The `DbContext`: a primary constructor, a `DbSet` per table, and `OnModelCreating` applying the configurations. |
| `Names.cs` | What the templates share (`<%@ Assembly Src="Names.cs" %>`): names, types and relationships. |
| `codesmith.json` | `langVersion: "latest"` for the templates' own code; warnings reported. |
| `Entities.csp` | Generates from the PetShop sample database in this folder (`PetShop.db3`, SQLite). |

In the folder of a .NET project, which would compile the templates' own code too, leave it out in the `.csproj`
(`cs sample new` says the line, with the folder's path):

```xml
<ItemGroup><Compile Remove="ModernEntities/Names.cs" /></ItemGroup>
```

For IntelliSense in `Names.cs`, run `cs new code-project` here (an editor-only `CodeSmith.Templates.csproj`).

Run it from this folder:

```sh
cs generate Entities.csp
```

The files go to `Generated/`, listed in `Generated/Files.txt` (the output). A table that's gone takes its entity and
configuration with it: a file the last run listed and this one doesn't write is removed (`RemoveOutput`; `cs check`
says it's out of date). To use your own database, change the data source in `Entities.csp` (or pick one in the
editor's property grid), and `Namespace` and `ContextName`.

The generated project needs the EF Core package for the database (`Microsoft.EntityFrameworkCore.Sqlite`,
`Npgsql.EntityFrameworkCore.PostgreSQL`, ...). The tests generate the example, compile it against EF Core, build its
model and read every table of PetShop with it.
