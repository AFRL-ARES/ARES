using CsvHelper;
using Google.Protobuf.Collections;

namespace Ares.Core.Device.State;

public sealed class StringCollectionConverter : ICsvConverter<RepeatedField<string>>
{
  public RepeatedField<string> Read(CsvReader reader, int index)
  {
    var values = new RepeatedField<string>();
    var text = reader.GetStringOrNull(index);
    if(text is not null)
      values.AddRange(text.Split(','));

    return values;
  }

  public void Write(CsvWriter writer, RepeatedField<string>? value)
  {
    writer.WriteField(value is null ? string.Empty : string.Join(',', value));
  }
}
