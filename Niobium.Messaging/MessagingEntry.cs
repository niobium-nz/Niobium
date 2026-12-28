using System.Text.Json;
using System.Text.Json.Serialization;

namespace Niobium.Messaging
{
    public class MessagingEntry
    {
        public static MessagingEntry<T> Parse<T>(string json, Type? type = null)
        {
            MessagingEntry<T> result = new()
            { Body = json };

            if (type != null)
            {
                result.Type = MessagingEntry<T>.BuildTypeFullName(type);
            }

            return result;
        }
    }

    public class MessagingEntry<T> : IAsyncDisposable
    {
        private static readonly JsonSerializerOptions SerializationOptions = new(JsonSerializerDefaults.Web);
        private T? value;
        private bool disposed;

        public string Body { get; set; } = "{}";

        public string? Type { get; set; }

        public DateTimeOffset? Schedule { get; set; }

        /// <summary>
        /// Optional relative transport lifetime of this outgoing envelope. Null preserves
        /// the transport default. This is not an absolute business deadline, and receive
        /// or peek operations do not populate it as a new send instruction.
        /// Adapters must support or explicitly reject a supplied value.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TimeSpan? TimeToLive
        {
            get => field;
            set
            {
                if (value.HasValue && value.Value <= TimeSpan.Zero)
                    throw new ArgumentOutOfRangeException(nameof(TimeToLive), "Message lifetime must be positive.");
                field = value;
            }
        }

        public string ID { get; set; } = Guid.NewGuid().ToString();

        public DateTimeOffset? Timestamp { get; set; }

        public T Value
        {
            get
            {
                if (value == null)
                {
                    if (Type == null)
                    {
                        value = JsonSerializer.Deserialize<T>(Body, SerializationOptions)!;
                    }
                    else
                    {
                        Type? type = System.Type.GetType(Type);
                        value = (T)JsonSerializer.Deserialize(Body, type!, SerializationOptions)!;
                    }
                }

                return value;
            }
            set
            {
                if (value == null)
                {
                    Body = "{}";
                    Type = null;
                }
                else
                {
                    Body = JsonSerializer.Serialize(value, SerializationOptions);
                    Type = BuildTypeFullName(value.GetType());
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!disposed)
            {
                await DisposeAsync(true);
            }

            disposed = true;
            GC.SuppressFinalize(this);
        }

        protected virtual ValueTask DisposeAsync(bool disposing)
        {
            return ValueTask.CompletedTask;
        }

        internal static string BuildTypeFullName(Type type)
        {
            return $"{type.FullName}, {type.Assembly.GetName().Name}";
        }
    }
}
