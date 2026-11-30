using Hearth.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hearth.Infrastructure.Persistence.Configurations;

internal sealed class CategoryBudgetConfiguration : IEntityTypeConfiguration<CategoryBudget>
{
    public void Configure(EntityTypeBuilder<CategoryBudget> builder)
    {
        builder.ToTable("category_budgets");

        builder.HasKey(budget => budget.Id)
            .HasName("pk_category_budgets");

        builder.Property(budget => budget.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(budget => budget.AccountId)
            .HasColumnName("account_id")
            .IsRequired();

        builder.Property(budget => budget.CategoryId)
            .HasColumnName("category_id")
            .IsRequired();

        builder.Property(budget => budget.LimitAmount)
            .HasColumnName("limit_amount")
            .HasColumnType("numeric(18,2)")
            .IsRequired();

        builder.HasOne<Account>()
            .WithMany()
            .HasForeignKey(budget => budget.AccountId)
            .HasConstraintName("fk_category_budgets_accounts_account_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Category>()
            .WithMany()
            .HasForeignKey(budget => budget.CategoryId)
            .HasConstraintName("fk_category_budgets_categories_category_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(budget => new { budget.AccountId, budget.CategoryId })
            .HasDatabaseName("ux_category_budgets_account_id_category_id")
            .IsUnique();

        builder.HasIndex(budget => budget.CategoryId)
            .HasDatabaseName("ix_category_budgets_category_id");
    }
}
