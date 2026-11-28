using Ares.Datamodel.Templates;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ares.Core.EntityConfigurations.Execution.Commands;

internal class CommandMetadataEntityConfiguration : AresEntityTypeBaseConfiguration<CommandMetadata>
{
  public override void Configure(EntityTypeBuilder<CommandMetadata> builder)
  {
    base.Configure(builder);
    // These datamodel fields belong to the campaign wizard and are not part of this database schema.
    builder.Ignore(metadata => metadata.DeviceCategory);
    builder.Ignore(metadata => metadata.DeviceDriverId);
    builder.Ignore(metadata => metadata.DeviceDriverVersion);
    builder.HasMany(commandMetadata => commandMetadata.ParameterMetadatas)
      .WithOne()
      .OnDelete(DeleteBehavior.ClientCascade);

    builder.HasOne(commandMetadata => commandMetadata.OutputMetadata)
      .WithOne()
      .HasForeignKey<OutputMetadata>()
      .IsRequired();

    builder.Navigation(commandMetadata => commandMetadata.ParameterMetadatas)
      .AutoInclude();

    builder.Navigation(commandMetadata => commandMetadata.OutputMetadata)
      .AutoInclude();
  }
}
