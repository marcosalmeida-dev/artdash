using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArtDash.Infrastructure.Persistence.Configurations;

internal sealed class LoyaltyProgramConfiguration : IEntityTypeConfiguration<LoyaltyProgram>
{
    public void Configure(EntityTypeBuilder<LoyaltyProgram> builder)
    {
        builder.ToTable("LoyaltyPrograms");
        builder.Property(p => p.Name).HasMaxLength(LoyaltyProgram.NameMaxLength).IsRequired();
        builder.Property(p => p.Description).HasMaxLength(LoyaltyProgram.DescriptionMaxLength);
        builder.Property(p => p.RewardDescription).HasMaxLength(LoyaltyProgram.RewardDescriptionMaxLength);

        // R$ (2 decimals) or a quantity in the unit of sale (3 decimals, like order items).
        builder.Property(p => p.Step).HasPrecision(18, 3);

        // JSON list of product ids (["..."]); read whole and passed to queries as a parameter.
        builder.PrimitiveCollection(p => p.ProductIds);

        builder.Property(p => p.CreatedBy).HasMaxLength(150);
        builder.Property(p => p.UpdatedBy).HasMaxLength(150);
        builder.Property(p => p.DeletedBy).HasMaxLength(150);
        builder.Ignore(p => p.IsDeleted);

        builder.HasIndex(p => new { p.TenantId, p.StartsOn });
    }
}

internal sealed class LoyaltyAdjustmentConfiguration : IEntityTypeConfiguration<LoyaltyAdjustment>
{
    public void Configure(EntityTypeBuilder<LoyaltyAdjustment> builder)
    {
        builder.ToTable("LoyaltyAdjustments");
        builder.Property(a => a.Reason).HasMaxLength(LoyaltyAdjustment.ReasonMaxLength).IsRequired();
        builder.Property(a => a.CreatedBy).HasMaxLength(150);
        builder.Property(a => a.UpdatedBy).HasMaxLength(150);

        builder.HasOne<LoyaltyProgram>().WithMany().HasForeignKey(a => a.ProgramId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Customer>().WithMany().HasForeignKey(a => a.CustomerId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(a => new { a.TenantId, a.ProgramId, a.CustomerId });
        builder.HasIndex(a => a.CustomerId);
    }
}
