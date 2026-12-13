using Ares.Services;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ares.Core.EntityConfigurations.Device.Drivers;

public class DeviceDriverEntityConfiguration : AresEntityTypeBaseConfiguration<DriverInfo>
{
  public override void Configure(EntityTypeBuilder<DriverInfo> builder)
  {
    base.Configure(builder);
    // The API reads these metadata fields from the active driver's manifest.
    builder.Ignore(driver => driver.ConnectionType);
    builder.Ignore(driver => driver.SettingsSchema);
  }
}
