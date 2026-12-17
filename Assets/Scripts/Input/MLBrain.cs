using System;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FightTrainer.Core;
using FightTrainer.Rounds;
using FightTrainer.Training;

namespace FightTrainer.InputSources
{
    /// <summary>
    /// The trained brain as a "button presser" (PDD §5, §11).
    ///
    /// Every decisionInterval ticks (~0.1s) it sends the situation (StateEncoder, 51 numbers) to the
    /// local Python server, gets back a probability for each of the 11 buttons, and picks one at
    /// random according to those probabilities (so it plays in the trainer's STYLE, rather than
    /// always repeating the single most likely button). It holds that button until the next decision.
    ///
    /// If the server isn't running, or this fighter has no trained brain yet, it falls back to the
    /// Rookie AI, exactly as the PDD describes for an untrained fighter.
    ///
    /// Plain C# (no UnityEngine): the socket runs on a background task; GetAction waits a few
    /// milliseconds for the answer (localhost normally replies in about one).
    /// </summary>
    public class MLBrain : IInputSource, IDisposable
    {
        public string SourceTag { get { return "model"; } }
        public bool IsHuman { get { return false; } }

        // ---- Settings ----
        public string fighterName;
        public string url;
        /// <summary>How long GetAction waits for the server's answer before reusing the last button.</summary>
        public int answerTimeoutMs = 5;
        /// <summary>1 = play exactly the learned mix. Lower = stick to the most likely button more.</summary>
        public float temperature = 1f;

        // ---- Status (read by the HUD / debug overlay) ----
        public bool Connected { get { return connected; } }
        public bool Trained { get { return trained; } }
        public bool Training { get { return trainRequested || training; } }
        public int Samples { get { return samples; } }
        public float ValAccuracy { get { return valAccuracy; } }
        public string StatusMessage { get { return statusMessage; } }
        public bool UsingFallback { get; private set; }
        public FighterAction LastDecision { get; private set; }
        public string LastReason { get; private set; }
        public float[] LastProbs { get; private set; }

        private readonly IInputSource fallback;
        private readonly Random rng;
        private int ticksUntilDecision;

        // Shared with the background task.
        private readonly object gate = new object();
        private readonly SemaphoreSlim wake = new SemaphoreSlim(0);
        private readonly ManualResetEventSlim answered = new ManualResetEventSlim(false);
        private readonly CancellationTokenSource cancel = new CancellationTokenSource();
        private string pendingAct;
        private int pendingId;
        private float[] answerProbs;
        private int answerId = -1;
        private int requestCounter;
        private volatile bool trainRequested;
        private volatile bool training;
        private volatile bool connected;
        private volatile bool trained;
        private volatile int samples;
        private volatile float valAccuracy;
        private volatile string statusMessage = "Brain: connecting...";

        public MLBrain(string fighterName, IInputSource fallback, int seed, string url = "ws://127.0.0.1:8765/ws")
        {
            this.fighterName = fighterName;
            this.fallback = fallback;
            this.url = url;
            rng = new Random(seed);
            LastReason = "";
            Task.Run(() => RunAsync(cancel.Token));
        }

        /// <summary>Ask the server to retrain this fighter from its recordings and swap in the new brain.</summary>
        public void RequestTraining()
        {
            if (!connected) { statusMessage = "Brain server not running: start it with  python server.py  in the ml folder"; return; }
            trainRequested = true;
            statusMessage = "Training...";
            wake.Release();
        }

        // ------------------------------------------------------------------ IInputSource

        public FighterAction GetAction(FightMatch match, int fighterIndex)
        {
            if (!connected || !trained || Training)
            {
                UsingFallback = true;
                ticksUntilDecision = 0;
                LastProbs = null;
                LastDecision = fallback.GetAction(match, fighterIndex);
                LastReason = !connected ? "brain server offline, using Rookie"
                           : Training ? "training, using Rookie meanwhile"
                           : "no trained brain yet, using Rookie";
                return LastDecision;
            }
            UsingFallback = false;

            if (ticksUntilDecision > 0)
            {
                ticksUntilDecision--;
                return LastDecision;
            }
            ticksUntilDecision = match.config.decisionInterval - 1;

            float[] probs = Ask(StateEncoder.Encode(match, fighterIndex));
            if (probs == null || probs.Length != FighterActions.Count)
            {
                LastReason = "no answer in time, repeating";
                return LastDecision;
            }

            LastProbs = probs;
            LastDecision = (FighterAction)Sample(probs);
            LastReason = Describe(probs);
            return LastDecision;
        }

        public void OnActionResult(FighterAction action, bool accepted)
        {
            if (UsingFallback) fallback.OnActionResult(action, accepted);
        }

        public CornerAction ChooseCorner(FightMatch match, int fighterIndex)
        {
            ticksUntilDecision = 0;
            // The corner choice isn't learned yet: patch up when hurt, otherwise recover stamina.
            CornerAction rookieChoice = fallback.ChooseCorner(match, fighterIndex);
            return rookieChoice != CornerAction.None ? rookieChoice : CornerAction.CatchBreath;
        }

        // ------------------------------------------------------------------ asking the server

        private float[] Ask(float[] state)
        {
            StringBuilder sb = new StringBuilder(512);
            int id;
            lock (gate)
            {
                id = ++requestCounter;
                sb.Append("{\"t\":\"act\",\"id\":").Append(id).Append(",\"s\":[");
                for (int i = 0; i < state.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(state[i].ToString("0.####", CultureInfo.InvariantCulture));
                }
                sb.Append("]}");
                pendingAct = sb.ToString();
                pendingId = id;
                answered.Reset();
            }
            wake.Release();

            answered.Wait(answerTimeoutMs);
            lock (gate)
            {
                return answerId == id ? answerProbs : null;
            }
        }

        private int Sample(float[] probs)
        {
            // Temperature reshapes the distribution: p^(1/T), renormalised.
            double[] w = new double[probs.Length];
            double total = 0;
            double power = 1.0 / Math.Max(0.05f, temperature);
            for (int i = 0; i < probs.Length; i++)
            {
                w[i] = Math.Pow(Math.Max(0f, probs[i]), power);
                total += w[i];
            }
            if (total <= 0) return 0;
            double roll = rng.NextDouble() * total;
            for (int i = 0; i < w.Length; i++)
            {
                roll -= w[i];
                if (roll <= 0) return i;
            }
            return w.Length - 1;
        }

        /// <summary>Top three buttons and their chances, e.g. "Heavy 54% · Jab 20% · Back 9%".</summary>
        private static string Describe(float[] probs)
        {
            StringBuilder sb = new StringBuilder();
            bool[] used = new bool[probs.Length];
            for (int n = 0; n < 3; n++)
            {
                int best = -1;
                for (int i = 0; i < probs.Length; i++)
                    if (!used[i] && (best < 0 || probs[i] > probs[best])) best = i;
                used[best] = true;
                if (n > 0) sb.Append(" · ");
                sb.Append((FighterAction)best).Append(' ').Append((int)Math.Round(probs[best] * 100)).Append('%');
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ background socket loop

        private async Task RunAsync(CancellationToken token)
        {
            byte[] buffer = new byte[16384];
            while (!token.IsCancellationRequested)
            {
                ClientWebSocket socket = new ClientWebSocket();
                try
                {
                    await socket.ConnectAsync(new Uri(url), token).ConfigureAwait(false);
                    await SendAsync(socket, "{\"t\":\"hello\",\"fighter\":\"" + fighterName + "\",\"features\":" +
                        StateEncoder.Size + ",\"actions\":" + FighterActions.Count + "}", token).ConfigureAwait(false);
                    ReadInfo(await ReceiveAsync(socket, buffer, token).ConfigureAwait(false));
                    connected = true;

                    while (!token.IsCancellationRequested)
                    {
                        await wake.WaitAsync(token).ConfigureAwait(false);

                        if (trainRequested)
                        {
                            trainRequested = false;
                            training = true;
                            await SendAsync(socket, "{\"t\":\"train\"}", token).ConfigureAwait(false);
                            ReadInfo(await ReceiveAsync(socket, buffer, token).ConfigureAwait(false));
                            training = false;
                        }

                        string act;
                        int id;
                        lock (gate) { act = pendingAct; id = pendingId; pendingAct = null; }
                        if (act == null) continue;

                        await SendAsync(socket, act, token).ConfigureAwait(false);
                        float[] probs = ParseProbs(await ReceiveAsync(socket, buffer, token).ConfigureAwait(false));
                        lock (gate) { answerProbs = probs; answerId = id; }
                        answered.Set();
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception)
                {
                    // Server not running, or it went away. Fall back to the Rookie and keep retrying.
                }
                finally
                {
                    connected = false;
                    training = false;
                    socket.Dispose();
                }

                if (token.IsCancellationRequested) break;
                statusMessage = "Brain server offline (start it with  python server.py  in the ml folder)";
                try { await Task.Delay(2000, token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
        }

        private static Task SendAsync(ClientWebSocket socket, string text, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            return socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token);
        }

        private static async Task<string> ReceiveAsync(ClientWebSocket socket, byte[] buffer, CancellationToken token)
        {
            int length = 0;
            while (true)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer, length, buffer.Length - length), token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
                length += result.Count;
                if (result.EndOfMessage) break;
                if (length >= buffer.Length) throw new WebSocketException("message too large");
            }
            return Encoding.UTF8.GetString(buffer, 0, length);
        }

        // ------------------------------------------------------------------ tiny JSON readers

        private void ReadInfo(string json)
        {
            trained = json.Contains("\"trained\": true") || json.Contains("\"trained\":true");
            samples = (int)ReadNumber(json, "samples");
            valAccuracy = ReadNumber(json, "val_acc");
            string msg = ReadString(json, "msg");
            if (msg != null) statusMessage = msg;
        }

        private static float ReadNumber(string json, string key)
        {
            int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            if (i < 0) return 0f;
            i = json.IndexOf(':', i) + 1;
            int end = i;
            while (end < json.Length && json[end] != ',' && json[end] != '}') end++;
            float value;
            return float.TryParse(json.Substring(i, end - i).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0f;
        }

        private static string ReadString(string json, string key)
        {
            int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            if (i < 0) return null;
            int start = json.IndexOf('"', json.IndexOf(':', i)) + 1;
            int end = json.IndexOf('"', start);
            return start > 0 && end > start ? json.Substring(start, end - start) : null;
        }

        private static float[] ParseProbs(string json)
        {
            int i = json.IndexOf("\"p\"", StringComparison.Ordinal);
            if (i < 0) return null;
            int open = json.IndexOf('[', i);
            int close = open < 0 ? -1 : json.IndexOf(']', open);
            if (open < 0 || close < 0) return null; // "p": null -> no trained brain
            string[] parts = json.Substring(open + 1, close - open - 1).Split(',');
            float[] probs = new float[parts.Length];
            for (int k = 0; k < parts.Length; k++)
                if (!float.TryParse(parts[k].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out probs[k])) return null;
            return probs;
        }

        public void Dispose()
        {
            cancel.Cancel();
            wake.Release();
        }
    }
}
