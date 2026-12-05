using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Platform;
using OMTS.Domain.Entities.Purchasing;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Infrastructure.Persistence.Configurations.Platform;

/// <summary>
/// One table for the user groups of the products and of the supply items: Kind tells them apart and a name is unique within its kind. The database does not
/// stop a product or a child group from naming a group of the other kind; the typed parent and the services do (a group is looked up within its kind).
/// </summary>
internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public const string ProductKind = "Product";
    public const string InputItemKind = "InputItem";

    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("Categories", t => t.HasCheckConstraint("CK_Categories_Kind", $"[Kind] IN (N'{ProductKind}', N'{InputItemKind}')"));
        builder.HasDiscriminator<string>("Kind").HasValue<ProductCategory>(ProductKind).HasValue<InputItemCategory>(InputItemKind);
        builder.Property<string>("Kind").HasMaxLength(10);
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.HasIndex("Kind", nameof(Category.Name)).IsUnique();
    }
}

internal sealed class ProductCategoryConfiguration : IEntityTypeConfiguration<ProductCategory>
{
    public void Configure(EntityTypeBuilder<ProductCategory> builder) =>
        builder.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
}

internal sealed class InputItemCategoryConfiguration : IEntityTypeConfiguration<InputItemCategory>
{
    public void Configure(EntityTypeBuilder<InputItemCategory> builder) =>
        builder.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
}
