using OMTS.Domain.Common;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Platform;
using OMTS.Domain.Entities.Purchasing;

namespace OMTS.Domain.Entities.Sales;

/// <summary>
/// A kind of oysters the cooperative sells by the kg (SALE-11, BR-SALE-05). Its code (SP000001, typed or generated) and its name are unique, discontinued and deleted products included; a Discontinued
/// product is not offered on new requests and invoices and can be resumed (GBR-01). Prices and quantities are per kg, the base unit; other units (lồng, thùng…) carry a factor in kg. The stock of the
/// product comes from harvest lots split per product (<see cref="ProductStockMovement"/>); a product that was used is hidden when deleted, never removed.
/// </summary>
public class Product : AuditableEntity, IHasStatus
{
    /// <summary>Public code (SP000001, typed or generated); empty only on catalogue entries that were made before products carried a code.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Optional validity window of the catalogue entry: outside it the product is not offered to traders.</summary>
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>List price per kg, in whole VND, above 0. Past prices are kept in <see cref="ProductPriceChange"/> and the audit log (BR-SALE-05).</summary>
    public decimal UnitPrice { get; set; }

    /// <summary>The user group ("Nhóm hàng"), optional.</summary>
    public Guid? CategoryId { get; set; }
    public ProductCategory? Category { get; set; }

    public string? Description { get; set; }
    public string? Note { get; set; }

    /// <summary>Reorder level and ceiling in kg, optional.</summary>
    public decimal? MinKg { get; set; }
    public decimal? MaxKg { get; set; }

    /// <summary>Commercial size (shell length, cm), optional: the minimum alone is an exact size, with the maximum a range ("8-12 cm"). 0 &lt; min &lt;= max &lt;= 60.</summary>
    public decimal? SizeMinCm { get; set; }
    public decimal? SizeMaxCm { get; set; }

    /// <summary>
    /// The output VAT rate a new order line or invoice line of this product starts with ("thuế bán ra"); the list price is without VAT. KCT until the Owner chooses another. A line copies the rate, so editing the
    /// product or the rate changes no document that exists.
    /// </summary>
    public Guid SalesVatRateId { get; set; } = VatRateIds.Kct;
    public VatRate SalesVatRate { get; set; } = null!;

    /// <summary>A deleted product that had history: no list shows it, its documents still name it.</summary>
    public bool IsHidden { get; set; }

    public ICollection<ProductUnit> Units { get; set; } = [];
    public ICollection<ProductPhoto> Photos { get; set; } = [];

    public int StatusId { get; set; } = StatusIds.Usage.InUse;
    public Status Status { get; set; } = null!;
}
