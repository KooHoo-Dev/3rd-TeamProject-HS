using Newtonsoft.Json;

namespace HelloServer
{
    public static class RoomMessageJson
    {
        public static string Serialize(object message)
        {
            return JsonConvert.SerializeObject(message);
        }

        public static string SerializeIndented(object message)
        {
            return JsonConvert.SerializeObject(message, Formatting.Indented);
        }

        public static T Deserialize<T>(string json)
        {
            return JsonConvert.DeserializeObject<T>(json);
        }
    }
}
