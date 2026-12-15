using System;
using System.Linq;
using System.Reflection;
using BenchmarkDotNet.Attributes;
using IqOptionApiDotNet.Logging;
using IqOptionApiDotNet.utilities;
using IqOptionApiDotNet.Ws;
using IqOptionApiDotNet.Ws.Base;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;

namespace IqOptionApiDotNet.Benchmarks
{
    /// <summary>
    /// Compares the previous incoming-message dispatch (parse, re-serialize, parse again, linear scan,
    /// MethodInfo.Invoke) with the current one, using real message shapes from the IQ Option socket.
    /// </summary>
    [MemoryDiagnoser]
    public class MessageDispatchBenchmarks
    {
        private sealed class OfflineClient : IqOptionWebSocketClient
        {
            public OfflineClient() : base("offline") { }
            protected override void InitialSocket(string secureToken) { }
        }

        private const string CandleGenerated =
            "{\"name\":\"candle-generated\",\"msg\":{\"active_id\":1,\"size\":5,\"at\":1534758724313867200," +
            "\"from\":1534758720,\"to\":1534758725,\"id\":3607348,\"open\":1.141055,\"close\":1.14107," +
            "\"min\":1.141035,\"max\":1.14107,\"ask\":1.14115,\"bid\":1.14099,\"volume\":0}}";

        private const string OptionClosed =
            "{\"name\":\"option-closed\",\"msg\":{\"option_id\":12345,\"user_id\":7,\"balance_id\":42," +
            "\"amount\":2,\"result\":\"win\",\"actual_expire\":1700000000}}";

        private const string Balances =
            "{\"request_id\":\"abc\",\"name\":\"balances\",\"msg\":[{\"id\":1,\"user_id\":7,\"type\":1,\"amount\":10.5," +
            "\"currency\":\"USD\"},{\"id\":2,\"user_id\":7,\"type\":4,\"amount\":10000,\"currency\":\"USD\"}]}";

        private OfflineClient _client;

        [Params("candle-generated", "option-closed", "balances")]
        public string Topic { get; set; }

        private string _message;

        [GlobalSetup]
        public void Setup()
        {
            IqOptionApiLog.LoggerFactory = NullLoggerFactory.Instance;
            _client = new OfflineClient();
            _message = Topic switch
            {
                "candle-generated" => CandleGenerated,
                "option-closed" => OptionClosed,
                _ => Balances,
            };
        }

        [GlobalCleanup]
        public void Cleanup() => _client.Dispose();

        [Benchmark(Baseline = true)]
        public void Previous() => LegacyDispatcher.Dispatch(_client, _message);

        [Benchmark]
        public void Current() => _client.SubscribeIncomingMessage(_message);

        /// <summary>
        /// A copy of the dispatch code from release 3.0.4, kept here only as the benchmark baseline.
        /// </summary>
        private static class LegacyDispatcher
        {
            private static readonly (SubscribeForTopicNameAttribute Attribute, MethodInfo Method)[] Methods =
                typeof(IqOptionWebSocketClient).GetMethods()
                    .Where(x => x.GetCustomAttribute(typeof(SubscribeForTopicNameAttribute)) != null)
                    .Select(x => ((SubscribeForTopicNameAttribute) x.GetCustomAttribute(typeof(SubscribeForTopicNameAttribute)), x))
                    .ToArray();

            public static void Dispatch(IqOptionWebSocketClient client, string x)
            {
                var msg = JsonConvert.DeserializeObject<WsMessageBase<object>>(x);
                var methods = Methods.Where(m => m.Attribute.TopicName == msg.Name);
                if (methods.Any())
                {
                    foreach (var method in Methods.Where(m => m.Attribute.TopicName == msg.Name))
                    {
                        var args = JsonConvert.DeserializeObject(msg.Message.ToString(), method.Attribute.ArgumentType);
                        method.Method.Invoke(client, new[] { args });
                    }
                }
            }
        }
    }
}
