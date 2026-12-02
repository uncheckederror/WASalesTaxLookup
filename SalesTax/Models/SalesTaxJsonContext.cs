using System.Text.Json.Serialization;

namespace SalesTax.Models;

[JsonSerializable(typeof(TaxRate))]
public partial class SalesTaxJsonContext : JsonSerializerContext
{
}
