// The records are the tables of Records.csp's database. They're in no file of this project: the build generated them,
// and generates them again when the .csp or a template changes.
var records = typeof(Program).Assembly.GetTypes().Where(t => t.Namespace == "PetShop.Data").OrderBy(t => t.Name).ToList();
Console.WriteLine("Generated as it built:");
foreach (var record in records)
    Console.WriteLine($"  {record.Name} ({string.Join(", ", record.GetProperties().Select(p => p.Name))})");
