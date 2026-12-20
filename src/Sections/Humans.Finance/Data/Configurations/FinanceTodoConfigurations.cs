using Humans.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Humans.Finance.Data.Configurations;

internal sealed class ManualTodoItemConfiguration : IEntityTypeConfiguration<ManualTodoItem>
{
    public void Configure(EntityTypeBuilder<ManualTodoItem> b)
    {
        b.ToTable("finance_manual_todo_items");
        b.HasKey(x => x.Id);
        b.Property(x => x.Text).IsRequired().HasMaxLength(200);
        b.Property(x => x.Amount).HasColumnType("numeric(12,2)");
    }
}

internal sealed class DailyAccountDifferenceConfiguration : IEntityTypeConfiguration<DailyAccountDifference>
{
    public void Configure(EntityTypeBuilder<DailyAccountDifference> b)
    {
        b.ToTable("finance_daily_account_differences");
        b.HasKey(x => x.Date);
        b.Property(x => x.Difference).HasColumnType("numeric(12,2)");
    }
}
