using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Bonsai.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CoenRigs.Logging
{
    public class JsonWriter : FileSink<string, StreamWriter>
    {
        protected override StreamWriter CreateWriter(string fileName, string input)
        {
            return new StreamWriter(fileName);
        }

        protected override void Write(StreamWriter writer, string input)
        {
            // A date-like text stays the text it is: read as a date, 10:00+01:00 was written back in the PC's own offset.
            var parsed = JsonConvert.DeserializeObject<JToken>(input, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
            var formatted = parsed.ToString(Formatting.Indented);
            writer.WriteLine(formatted);
            // Flushed at once: a settings file is one write, and a workflow that ends right after it must not lose it
            // (an empty Settings file on CI, when the write was still buffered at exit).
            writer.Flush();
        }
    }
}
