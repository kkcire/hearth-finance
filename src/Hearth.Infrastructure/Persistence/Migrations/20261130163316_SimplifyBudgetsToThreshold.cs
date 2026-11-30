using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hearth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SimplifyBudgetsToThreshold : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "limit_amount",
                table: "category_budgets",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE category_budgets cb
                SET limit_amount = latest.amount
                FROM (
                    SELECT DISTINCT ON (category_budget_id)
                        category_budget_id,
                        amount
                    FROM category_budget_amount_changes
                    ORDER BY category_budget_id, effective_from DESC
                ) latest
                WHERE cb.id = latest.category_budget_id;
                """);

            migrationBuilder.Sql(
                """
                DELETE FROM category_budgets
                WHERE limit_amount IS NULL OR limit_amount <= 0;
                """);

            migrationBuilder.Sql(
                """
                DELETE FROM category_budgets
                WHERE id IN (
                    SELECT id
                    FROM (
                        SELECT
                            id,
                            ROW_NUMBER() OVER (
                                PARTITION BY account_id, category_id
                                ORDER BY
                                    CASE WHEN end_month IS NULL THEN 0 ELSE 1 END ASC,
                                    end_month DESC NULLS FIRST,
                                    start_month DESC,
                                    id DESC
                            ) AS rn
                        FROM category_budgets
                    ) ranked
                    WHERE ranked.rn > 1
                );
                """);

            migrationBuilder.AlterColumn<decimal>(
                name: "limit_amount",
                table: "category_budgets",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,2)",
                oldPrecision: 18,
                oldScale: 2,
                oldNullable: true);

            migrationBuilder.DropTable(
                name: "category_budget_amount_changes");

            migrationBuilder.DropIndex(
                name: "ix_category_budgets_account_id_category_id",
                table: "category_budgets");

            migrationBuilder.DropColumn(
                name: "end_month",
                table: "category_budgets");

            migrationBuilder.DropColumn(
                name: "start_month",
                table: "category_budgets");

            migrationBuilder.CreateIndex(
                name: "ux_category_budgets_account_id_category_id",
                table: "category_budgets",
                columns: new[] { "account_id", "category_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_category_budgets_account_id_category_id",
                table: "category_budgets");

            migrationBuilder.DropColumn(
                name: "limit_amount",
                table: "category_budgets");

            migrationBuilder.AddColumn<int>(
                name: "end_month",
                table: "category_budgets",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "start_month",
                table: "category_budgets",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "category_budget_amount_changes",
                columns: table => new
                {
                    category_budget_id = table.Column<Guid>(type: "uuid", nullable: false),
                    effective_from = table.Column<int>(type: "integer", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_category_budget_amount_changes", x => new { x.category_budget_id, x.effective_from });
                    table.ForeignKey(
                        name: "fk_category_budget_amount_changes_category_budgets_category_budget_id",
                        column: x => x.category_budget_id,
                        principalTable: "category_budgets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_category_budgets_account_id_category_id",
                table: "category_budgets",
                columns: new[] { "account_id", "category_id" });
        }
    }
}
