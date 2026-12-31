using Ares.Core.Device.Helpers;
using Ares.Core.Device.State.Export.StateGetters;
using Ares.Datamodel.Device;
using CsvHelper;

namespace Ares.Core.Device.State.Export;

public class DeviceStateStreamProvider : IDeviceStateStreamProvider
{
  private readonly IDeviceStateGetter _deviceStateGetter;

  public DeviceStateStreamProvider(IDeviceStateGetter deviceStateGetter)
  {
    _deviceStateGetter = deviceStateGetter;
  }

  public async Task<IEnumerable<DeviceStateStream>> GetStream(DeviceStateRequestFilter request)
  {
    var stateMaps = await _deviceStateGetter.GetStates<DeviceState>(request);
    var exports = new List<DeviceStateStream>();

    var options = new CsvWriterOptions
    {
      NewLine = Environment.NewLine,
      Quoting = CsvQuoting.WhenNeededOrWhitespace
    };

    foreach(var map in stateMaps)
    {
      var stream = new MemoryStream();
      var records = ToDictionary(map.Value);
      if(records.Length > 0)
      {
        // Use the first record's keys to keep the column order consistent.
        var headers = records[0].Keys;
        await using var csv = CsvWriter.Create(stream, options, leaveOpen: true);
        foreach(var header in headers)
        {
          csv.WriteField(header);
        }
        await csv.EndRecordAsync();

        foreach(var record in records)
        {
          foreach(var header in headers)
          {
            record.TryGetValue(header, out var value);
            csv.WriteField(value ?? string.Empty);
          }
          await csv.EndRecordAsync();
        }
      }

      stream.Position = 0;
      exports.Add(new DeviceStateStream(Path.ChangeExtension(map.Key, "csv"), stream));
    }
    return exports;
  }

  private Dictionary<string, string>[] ToDictionary(IEnumerable<DeviceState> states)
  {
    var kvps = states
      .OrderBy(val => val.Timestamp)
      .Select(ToDictionary).ToArray();
    return kvps;
  }

  private Dictionary<string, string> ToDictionary(DeviceState state)
  {
    var dict = new Dictionary<string, string>
    {
      ["Timestamp"] = state.Timestamp.ToString()
    };
    foreach(var dataField in state.Data?.Fields ?? [])
    {
      dict[dataField.Key] = dataField.Value.GetValueAsString();
    }

    return dict;
  }
}
