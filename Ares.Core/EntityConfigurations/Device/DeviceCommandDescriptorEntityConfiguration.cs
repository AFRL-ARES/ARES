using Ares.Datamodel.Device;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ares.Core.EntityConfigurations.Device;

public class DeviceCommandDescriptorEntityConfiguration : AresEntityTypeBaseConfiguration<DeviceCommandDescriptor>
{
    public override void Configure(EntityTypeBuilder<DeviceCommandDescriptor> builder)
    {
        base.Configure(builder);
        // The shared contract carries widget hints. ARES's current database schema does not store them.
        builder.Ignore(command => command.WidgetDescriptors);
    }
}