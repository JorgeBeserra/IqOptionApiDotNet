using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using IqOptionApiDotNet.Models;
using IqOptionApiDotNet.utilities;
using IqOptionApiDotNet.Ws;
using NUnit.Framework;

namespace IqOptionApiDotNet.Tests.ws
{
    public class MessageDispatchTests
    {
        private sealed class OfflineClient : IqOptionWebSocketClient
        {
            public OfflineClient() : base("offline") { }
            protected override void InitialSocket(string secureToken) { }
        }

        private static void Dispatch(IqOptionWebSocketClient client, string json)
        {
            var dispatch = typeof(IqOptionWebSocketClient).GetMethod("SubscribeIncomingMessage",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            dispatch.Invoke(client, new object[] { json });
        }

        [Test]
        public void EveryPublicTopicMethodIsRegisteredOnce()
        {
            var expected = typeof(IqOptionWebSocketClient).GetMethods()
                .Count(m => m.GetCustomAttribute<SubscribeForTopicNameAttribute>() != null);
            var table = (IDictionary)typeof(IqOptionWebSocketClient)
                .GetField("_topicHandlers", BindingFlags.Static | BindingFlags.NonPublic)!
                .GetValue(null)!;
            var registered = table.Values.Cast<Array>().Sum(handlers => handlers.Length);
            Assert.That(expected, Is.GreaterThan(0));
            Assert.That(registered, Is.EqualTo(expected));
        }

        [Test]
        public void CandleGeneratedReachesTheQuoteObservable()
        {
            using var client = new OfflineClient();
            CurrentCandle? received = null;
            using var subscription = client.CandleInfoObservable.Subscribe(value => received = value);
            Dispatch(client,
                "{\"name\":\"candle-generated\",\"msg\":{\"active_id\":1,\"size\":5,\"at\":1534758724313867200," +
                "\"from\":1534758720,\"to\":1534758725,\"id\":3607348,\"open\":1.141055,\"close\":1.14107," +
                "\"min\":1.141035,\"max\":1.14107,\"ask\":1.14115,\"bid\":1.14099,\"volume\":0}}");
            Assert.That(received, Is.Not.Null);
            Assert.That(received!.ActivePair, Is.EqualTo(ActivePair.EURUSD));
            Assert.That(received.At, Is.EqualTo(1534758724313867200));
            Assert.That(received.Ask, Is.EqualTo(1.14115));
            Assert.That(received.Bid, Is.EqualTo(1.14099));
        }

        [Test]
        public void BalancesArrayIsDeserializedIntoTheHandlerArgument()
        {
            using var client = new OfflineClient();
            IEnumerable<Balance>? received = null;
            using var subscription = client.BalancesObservable.Subscribe(value => received = value);
            Dispatch(client,
                "{\"request_id\":\"abc\",\"name\":\"balances\",\"msg\":[{\"id\":1,\"type\":1,\"amount\":10.5}," +
                "{\"id\":2,\"type\":4,\"amount\":10000}]}");
            Assert.That(received, Is.Not.Null);
            Assert.That(received!.Select(b => b.Id), Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(received.First().Amount, Is.EqualTo(10.5m));
        }

        [Test]
        public void TimeSyncUpdatesServerTime()
        {
            using var client = new OfflineClient();
            Dispatch(client, "{\"name\":\"timeSync\",\"msg\":1534749247713}");
            Assert.That(client.ServerTime, Is.EqualTo(DateTimeOffset.FromUnixTimeMilliseconds(1534749247713)));
        }

        [Test]
        public void PayloadBeforeTopicNameIsStillDispatched()
        {
            using var client = new OfflineClient();
            OptionClosed? received = null;
            using var subscription = client.ClosedOptionObservable().Subscribe(value => received = value);
            Dispatch(client,
                "{\"msg\":{\"option_id\":99,\"balance_id\":42,\"result\":\"win\"},\"request_id\":\"r1\",\"name\":\"option-closed\"}");
            Assert.That(received, Is.Not.Null);
            Assert.That(received!.OptionId, Is.EqualTo(99));
            Assert.That(received.Result, Is.EqualTo(OrderResult.Win));
        }

        [TestCase("{\"name\":\"candle-generated\",\"msg\":null}")]
        [TestCase("{\"name\":\"candle-generated\",\"msg\":{\"active_id\":1")]
        public void NullOrTruncatedPayloadDoesNotReachHandlers(string json)
        {
            using var client = new OfflineClient();
            var calls = 0;
            using var subscription = client.CandleInfoObservable.Subscribe(_ => calls++);
            Assert.DoesNotThrow(() => Dispatch(client, json));
            Assert.That(calls, Is.EqualTo(0));
        }

        [TestCase("{\"name\":\"some-unknown-topic\",\"msg\":{\"a\":1}}")]
        [TestCase("{\"name\":\"candle-generated\"}")]
        [TestCase("not json")]
        public void UnexpectedMessagesAreIgnoredWithoutThrowing(string json)
        {
            using var client = new OfflineClient();
            Assert.DoesNotThrow(() => Dispatch(client, json));
        }
    }
}
