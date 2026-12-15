using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using IqOptionApiDotNet.extensions;
using IqOptionApiDotNet.utilities;
using IqOptionApiDotNet.Ws.Base;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace IqOptionApiDotNet.Ws
{
    public partial class IqOptionWebSocketClient
    {
        /// <summary>
        /// A compiled handler for one topic: converts the "msg" token to the handler's argument type
        /// and calls the handler method directly, without reflection.
        /// </summary>
        private sealed class TopicHandler
        {
            public TopicHandler(Type argumentType, Action<IqOptionWebSocketClient, object> invoke)
            {
                ArgumentType = argumentType;
                Invoke = invoke;
            }

            public Type ArgumentType { get; }
            public Action<IqOptionWebSocketClient, object> Invoke { get; }
        }

        // Same serializer settings that JsonConvert.DeserializeObject uses by default.
        private static readonly JsonSerializer _messageSerializer = JsonSerializer.CreateDefault();

        // Topic name -> handlers, built once from the [SubscribeForTopicName] methods.
        private static readonly Dictionary<string, TopicHandler[]> _topicHandlers = BuildTopicHandlers();

        private static Dictionary<string, TopicHandler[]> BuildTopicHandlers()
        {
            return typeof(IqOptionWebSocketClient).GetMethods()
                .Select(method => (method, attribute: method.GetCustomAttribute<SubscribeForTopicNameAttribute>()))
                .Where(x => x.attribute != null)
                .GroupBy(x => x.attribute.TopicName, StringComparer.Ordinal)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(x => new TopicHandler(x.attribute.ArgumentType, CompileInvoker(x.method))).ToArray(),
                    StringComparer.Ordinal);
        }

        private static Action<IqOptionWebSocketClient, object> CompileInvoker(MethodInfo method)
        {
            var client = Expression.Parameter(typeof(IqOptionWebSocketClient), "client");
            var argument = Expression.Parameter(typeof(object), "argument");
            var parameterType = method.GetParameters()[0].ParameterType;
            var call = Expression.Call(client, method, Expression.Convert(argument, parameterType));
            return Expression.Lambda<Action<IqOptionWebSocketClient, object>>(call, client, argument).Compile();
        }

        /// <summary>
        /// Reads an incoming message in a single forward pass. When the topic name comes before "msg"
        /// (the usual order from the server) and the topic has one handler, "msg" is deserialized straight
        /// into the handler's argument type without building an intermediate JSON tree.
        /// Dates are kept as the server sent them; they are converted only when the target type asks for it.
        /// </summary>
        private static void ReadEnvelope(string json, out string name, out JToken message,
            out TopicHandler handler, out object handlerArgument)
        {
            name = null;
            message = null;
            handler = null;
            handlerArgument = null;
            TopicHandler[] handlers = null;

            using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
            if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
                throw new JsonReaderException("Incoming message is not a JSON object.");

            while (reader.Read() && reader.TokenType == JsonToken.PropertyName)
            {
                switch ((string) reader.Value)
                {
                    case "name":
                        name = reader.ReadAsString();
                        if (name != null)
                            _topicHandlers.TryGetValue(name, out handlers);
                        break;

                    case "msg":
                        reader.Read();
                        if (reader.TokenType == JsonToken.Null)
                        {
                            // A null payload is treated like a missing one: no handler is called.
                            handler = null;
                            message = null;
                        }
                        else if (handlers != null && handlers.Length == 1)
                        {
                            handler = handlers[0];
                            handlerArgument = _messageSerializer.Deserialize(reader, handler.ArgumentType);
                        }
                        else
                        {
                            message = JToken.ReadFrom(reader);
                        }
                        break;

                    default:
                        reader.Skip();
                        break;
                }
            }

            if (reader.TokenType != JsonToken.EndObject)
                throw new JsonReaderException("Incoming message is not a complete JSON object.");
        }

        internal void SubscribeIncomingMessage(string x)
        {
            try
            {
                ReadEnvelope(x, out var name, out var message, out var directHandler, out var directArgument);
                SystemReconnectionTimer.BeginInit();

                switch (name)
                {
                    case MessageType.Authenticated:
                        var msgAuthenticated = x.JsonAs<WsAuthenticatedMessageBase<object>>();
                        _logger.LogDebug("Client Session Id: '{0}'", msgAuthenticated.ClientSessionId);
                        break;

                    case MessageType.Heartbeat:
                        SetHeartbeatTick((long) message);
                        break;

                    case MessageType.TimeSync:
                        SetServerTime((long) message);
                        break;

                    default:
                        if (directHandler != null)
                        {
                            directHandler.Invoke(this, directArgument);
                        }
                        else if (name != null && _topicHandlers.TryGetValue(name, out var handlers))
                        {
                            if (message == null)
                            {
                                _logger.LogDebug("Message topic '{0}' arrived without a 'msg' payload", name);
                            }
                            else
                            {
                                foreach (var handler in handlers)
                                {
                                    var args = message.ToObject(handler.ArgumentType, _messageSerializer);
                                    handler.Invoke(this, args);
                                }
                            }
                        }
                        else if (_logger.IsEnabled(LogLevel.Debug)) // not support subscribers
                        {
                            _logger.LogDebug("Not found handled method to support this kind of message topic '{0}'", name);
                        }

                        if (_logger.IsEnabled(LogLevel.Trace))
                            _logger.LogTrace("⬇ {0}", x);

                        break;
                }
            }
        catch (Exception ex)
            {
                _logger.LogError(ex.Message);
            }
        }
    }
}
