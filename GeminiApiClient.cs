using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace AgyDeck
{
    public class GeminiApiResult
    {
        public bool Ok;
        public bool Cancelled;
        public string Text;
        public string Error;
        public int InputTokens;
        public int OutputTokens;
        public int ThinkingTokens;
        public int TotalTokens;
    }

    public static class GeminiApiClient
    {
        public const string AgyModelId = "gemini-helium-low";
        public const string AgyModelLabel = "Gemini Helium (Low)";
        public const string AgyMediumModelId = "gemini-helium-medium";
        public const string AgyMediumModelLabel = "Gemini Helium (Medium)";
        public const string AgyXHighModelId = "gemini-helium-xhigh";
        public const string AgyXHighModelLabel = "Gemini Helium (XHigh)";
        public const string ApiModelId = "gemini-api:gemini-4-helium-medium";
        public const string ApiModelLabel = "Gemini Helium (Medium) \u00B7 API Backup";
        public const string ApiEndpointModel = "gemini-4-helium";
        public const string ApiThinkingLevel = "medium";

        private const long MaxInlineBinaryBytes = 8L * 1024L * 1024L;
        private const long MaxInlineTextBytes = 128L * 1024L;

        private static readonly HashSet<string> TextExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".md", ".csv", ".json", ".log", ".xml", ".yaml", ".yml",
            ".js", ".ts", ".jsx", ".tsx", ".mjs", ".py", ".cs", ".sql", ".html", ".css", ".ps1"
        };

        private static readonly Dictionary<string, string> BinaryMimes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { ".png", "image/png" },
            { ".jpg", "image/jpeg" },
            { ".jpeg", "image/jpeg" },
            { ".webp", "image/webp" },
            { ".gif", "image/gif" },
            { ".pdf", "application/pdf" },
            { ".mp3", "audio/mpeg" },
            { ".wav", "audio/wav" },
            { ".m4a", "audio/mp4" },
            { ".ogg", "audio/ogg" }
        };

        public static string NormalizeModel(string id)
        {
            string s = (id ?? "").Trim();
            if (string.Equals(s, ApiModelId, StringComparison.OrdinalIgnoreCase))
                return ApiModelId;
            if (string.Equals(s, AgyMediumModelId, StringComparison.OrdinalIgnoreCase))
                return AgyMediumModelId;
            if (string.Equals(s, AgyXHighModelId, StringComparison.OrdinalIgnoreCase))
                return AgyXHighModelId;
            return AgyModelId;
        }

        public static bool IsApiModel(string id)
        {
            return string.Equals((id ?? "").Trim(), ApiModelId, StringComparison.OrdinalIgnoreCase);
        }

        public static List<ModelInfo> GetAllowedModels()
        {
            return new List<ModelInfo>
            {
                new ModelInfo(AgyModelId, AgyModelLabel),
                new ModelInfo(AgyMediumModelId, AgyMediumModelLabel),
                new ModelInfo(AgyXHighModelId, AgyXHighModelLabel),
                new ModelInfo(ApiModelId, ApiModelLabel)
            };
        }

        public static string ResolveApiKey()
        {
            string k = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
            if (string.IsNullOrEmpty(k) || k.Trim().Length == 0)
            {
                try { k = Environment.GetEnvironmentVariable("GEMINI_API_KEY", EnvironmentVariableTarget.User); }
                catch { k = null; }
            }
            return k == null ? "" : k.Trim();
        }

        public static bool HasApiKey()
        {
            return !string.IsNullOrEmpty(ResolveApiKey());
        }

        public static GeminiApiResult StreamGenerate(
            TaskItem task,
            string promptText,
            List<TaskAttachment> turnAttachments,
            bool isFollowUp,
            int timeoutSec,
            Action<HttpWebRequest> registerRequest,
            Func<bool> isCancelled,
            Action<string> onTextDelta)
        {
            GeminiApiResult result = new GeminiApiResult { Ok = false, Text = "", Error = "" };
            string apiKey = ResolveApiKey();
            if (string.IsNullOrEmpty(apiKey))
            {
                result.Error = "GEMINI_API_KEY environment variable is not set.";
                return result;
            }

            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }

            string url = "https://generativelanguage.googleapis.com/v1beta/models/" + ApiEndpointModel + ":streamGenerateContent?alt=sse";
            List<object> contents = new List<object>();

            if (isFollowUp && task != null && task.Turns != null)
            {
                int count = task.Turns.Count;
                // Exclude the latest user turn if App already appended it before calling runner
                int end = count;
                if (end > 0 && string.Equals(task.Turns[end - 1].Role, "user", StringComparison.OrdinalIgnoreCase))
                    end--;
                int start = Math.Max(0, end - 12);
                for (int i = start; i < end; i++)
                {
                    TaskTurn t = task.Turns[i];
                    if (t == null || string.IsNullOrEmpty(t.Text)) continue;
                    string role = string.Equals(t.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "model" : "user";
                    contents.Add(new Dictionary<string, object>
                    {
                        { "role", role },
                        { "parts", new List<object> { new Dictionary<string, object> { { "text", t.Text } } } }
                    });
                }
            }

            List<object> userParts = new List<object>();
            string cleanPrompt = (promptText ?? "").Trim();
            if (string.IsNullOrEmpty(cleanPrompt)) cleanPrompt = "Please review the attached file(s).";
            userParts.Add(new Dictionary<string, object> { { "text", cleanPrompt } });

            if (turnAttachments != null)
            {
                for (int i = 0; i < turnAttachments.Count; i++)
                {
                    TaskAttachment a = turnAttachments[i];
                    if (a == null || string.IsNullOrEmpty(a.Path) || !File.Exists(a.Path)) continue;
                    try
                    {
                        FileInfo fi = new FileInfo(a.Path);
                        string ext = fi.Extension ?? "";
                        string mime;
                        if (BinaryMimes.TryGetValue(ext, out mime) && fi.Length <= MaxInlineBinaryBytes)
                        {
                            string b64 = Convert.ToBase64String(File.ReadAllBytes(a.Path));
                            userParts.Add(new Dictionary<string, object>
                            {
                                { "inlineData", new Dictionary<string, object> { { "mimeType", mime }, { "data", b64 } } }
                            });
                        }
                        else if (TextExts.Contains(ext) && fi.Length <= MaxInlineTextBytes)
                        {
                            string fileText = File.ReadAllText(a.Path, Encoding.UTF8);
                            userParts.Add(new Dictionary<string, object>
                            {
                                { "text", "\n--- Attached file: " + a.Name + " ---\n" + fileText }
                            });
                        }
                    }
                    catch { }
                }
            }

            contents.Add(new Dictionary<string, object>
            {
                { "role", "user" },
                { "parts", userParts }
            });

            Dictionary<string, object> body = new Dictionary<string, object>
            {
                { "contents", contents },
                { "systemInstruction", BuildSystemInstruction(cleanPrompt) },
                { "tools", BuildTools(cleanPrompt) },
                {
                    "generationConfig", new Dictionary<string, object>
                    {
                        { "thinkingConfig", new Dictionary<string, object> { { "thinkingLevel", ApiThinkingLevel } } }
                    }
                }
            };

            byte[] payload = Encoding.UTF8.GetBytes(JsonUtil.Serialize(body));
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Headers["x-goog-api-key"] = apiKey;
            req.Timeout = Math.Max(30, Math.Min(timeoutSec, 300)) * 1000;
            req.ReadWriteTimeout = req.Timeout;
            req.ContentLength = payload.Length;

            if (registerRequest != null) registerRequest(req);

            Timer cancelTimer = null;
            StringBuilder sb = new StringBuilder();
            List<string> sourceLines = new List<string>();
            HashSet<string> seenSourceUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                cancelTimer = new Timer(delegate
                {
                    try { req.Abort(); } catch { }
                }, null, req.Timeout, Timeout.Infinite);

                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(payload, 0, payload.Length);
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream respStream = resp.GetResponseStream())
                using (StreamReader reader = new StreamReader(respStream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (isCancelled != null && isCancelled())
                        {
                            result.Cancelled = true;
                            try { req.Abort(); } catch { }
                            return result;
                        }
                        if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                        string json = line.Substring(5).Trim();
                        if (string.IsNullOrEmpty(json) || json == "[DONE]") continue;

                        Dictionary<string, object> obj = JsonUtil.DeserializeDict(json);
                        if (obj == null) continue;

                        Dictionary<string, object> streamErr = JsonUtil.GetDict(obj, "error");
                        if (streamErr != null)
                        {
                            string emsg = JsonUtil.GetStr(streamErr, "message", "Gemini API stream error");
                            result.Error = JsonUtil.Truncate("Gemini API: " + emsg, 600);
                            return result;
                        }

                        Dictionary<string, object> usage = JsonUtil.GetDict(obj, "usageMetadata");
                        if (usage != null)
                        {
                            int inp = JsonUtil.GetInt(usage, "promptTokenCount", 0);
                            int outp = JsonUtil.GetInt(usage, "candidatesTokenCount", 0);
                            int think = JsonUtil.GetInt(usage, "thoughtsTokenCount", 0);
                            int tot = JsonUtil.GetInt(usage, "totalTokenCount", 0);
                            if (inp > result.InputTokens) result.InputTokens = inp;
                            if (outp > result.OutputTokens) result.OutputTokens = outp;
                            if (think > result.ThinkingTokens) result.ThinkingTokens = think;
                            if (tot > result.TotalTokens) result.TotalTokens = tot;
                        }

                        object candsObj;
                        if (!obj.TryGetValue("candidates", out candsObj)) continue;
                        System.Collections.ArrayList cands = candsObj as System.Collections.ArrayList;
                        if (cands == null || cands.Count == 0) continue;
                        Dictionary<string, object> cand = cands[0] as Dictionary<string, object>;
                        CollectGroundingSources(cand, sourceLines, seenSourceUrls);
                        Dictionary<string, object> content = JsonUtil.GetDict(cand, "content");
                        if (content == null) continue;
                        object partsObj;
                        if (!content.TryGetValue("parts", out partsObj)) continue;
                        System.Collections.ArrayList parts = partsObj as System.Collections.ArrayList;
                        if (parts == null) continue;

                        for (int i = 0; i < parts.Count; i++)
                        {
                            Dictionary<string, object> part = parts[i] as Dictionary<string, object>;
                            if (part == null) continue;
                            object isThoughtObj;
                            if (part.TryGetValue("thought", out isThoughtObj) && isThoughtObj is bool && (bool)isThoughtObj)
                                continue;
                            string piece = FormatPart(part);
                            if (!string.IsNullOrEmpty(piece))
                            {
                                sb.Append(piece);
                                if (onTextDelta != null) onTextDelta(piece);
                            }
                        }
                    }
                }

                string finalText = sb.ToString().Trim();
                if (sourceLines.Count > 0)
                {
                    string footer = "\n\n**Sources:**\n" + string.Join("\n", sourceLines.ToArray());
                    finalText = finalText + footer;
                    if (onTextDelta != null) onTextDelta(footer);
                }
                result.Ok = true;
                result.Text = finalText;
                if (string.IsNullOrEmpty(result.Text))
                    result.Text = "(Completed with no text output.)";
                return result;
            }
            catch (WebException wex)
            {
                if (isCancelled != null && isCancelled())
                {
                    result.Cancelled = true;
                    return result;
                }
                string errText = wex.Message;
                try
                {
                    if (wex.Response != null)
                    {
                        using (Stream es = wex.Response.GetResponseStream())
                        using (StreamReader er = new StreamReader(es, Encoding.UTF8))
                        {
                            string raw = er.ReadToEnd();
                            if (!string.IsNullOrEmpty(raw))
                            {
                                Dictionary<string, object> errObj = JsonUtil.DeserializeDict(raw);
                                Dictionary<string, object> inner = JsonUtil.GetDict(errObj, "error");
                                string msg = JsonUtil.GetStr(inner, "message", "");
                                errText = !string.IsNullOrEmpty(msg) ? ("Gemini API: " + msg) : raw;
                            }
                        }
                    }
                }
                catch { }
                result.Error = JsonUtil.Truncate(errText, 600);
                return result;
            }
            catch (Exception ex)
            {
                if (isCancelled != null && isCancelled())
                {
                    result.Cancelled = true;
                    return result;
                }
                result.Error = JsonUtil.Truncate(ex.Message, 600);
                return result;
            }
            finally
            {
                if (cancelTimer != null) cancelTimer.Dispose();
                if (registerRequest != null) registerRequest(null);
            }
        }

        private static bool IsMapsMode(string prompt)
        {
            return !string.IsNullOrEmpty(prompt) && prompt.TrimStart().StartsWith("/maps ", StringComparison.OrdinalIgnoreCase);
        }

        private static Dictionary<string, object> BuildSystemInstruction(string prompt)
        {
            string text = IsMapsMode(prompt)
                ? "You have Google Maps grounding enabled. Use Maps data for real places, addresses, hours, and directions. Answer concisely in Markdown in the user's language."
                : "You have live Google Search, URL Context (can fetch any link provided), and Python Code Execution enabled. Use Google Search for current facts, news, prices, jobs, weather, or exam rules; use URL Context to read linked pages; use Python Code Execution for calculations or data checks. Answer concisely in clean Markdown in the user's language and cite sources.";
            return new Dictionary<string, object>
            {
                { "parts", new List<object> { new Dictionary<string, object> { { "text", text } } } }
            };
        }

        private static List<object> BuildTools(string prompt)
        {
            if (IsMapsMode(prompt))
            {
                return new List<object>
                {
                    new Dictionary<string, object> { { "google_maps", new Dictionary<string, object>() } }
                };
            }
            return new List<object>
            {
                new Dictionary<string, object> { { "google_search", new Dictionary<string, object>() } },
                new Dictionary<string, object> { { "url_context", new Dictionary<string, object>() } },
                new Dictionary<string, object> { { "code_execution", new Dictionary<string, object>() } }
            };
        }

        private static string FormatPart(Dictionary<string, object> part)
        {
            string txt = JsonUtil.GetStr(part, "text", "");
            if (!string.IsNullOrEmpty(txt)) return txt;
            Dictionary<string, object> execCode = JsonUtil.GetDict(part, "executableCode");
            if (execCode != null)
            {
                string code = JsonUtil.GetStr(execCode, "code", "").Trim();
                if (!string.IsNullOrEmpty(code)) return "\n```python\n" + code + "\n```\n";
            }
            Dictionary<string, object> execRes = JsonUtil.GetDict(part, "codeExecutionResult");
            if (execRes != null)
            {
                string output = JsonUtil.GetStr(execRes, "output", "").Trim();
                if (!string.IsNullOrEmpty(output)) return "\n```text\n# Output\n" + output + "\n```\n";
            }
            return "";
        }

        private static void CollectGroundingSources(Dictionary<string, object> cand, List<string> sourceLines, HashSet<string> seenUrls)
        {
            if (cand == null || sourceLines.Count >= 12) return;
            Dictionary<string, object> gm = JsonUtil.GetDict(cand, "groundingMetadata");
            if (gm == null) return;
            object chunksObj;
            if (!gm.TryGetValue("groundingChunks", out chunksObj)) return;
            System.Collections.ArrayList chunks = chunksObj as System.Collections.ArrayList;
            if (chunks == null) return;
            for (int i = 0; i < chunks.Count && sourceLines.Count < 12; i++)
            {
                Dictionary<string, object> ch = chunks[i] as Dictionary<string, object>;
                if (ch == null) continue;
                Dictionary<string, object> web = JsonUtil.GetDict(ch, "web");
                Dictionary<string, object> maps = JsonUtil.GetDict(ch, "maps");
                Dictionary<string, object> src = web != null ? web : maps;
                if (src == null) continue;
                string uri = JsonUtil.GetStr(src, "uri", "").Trim();
                string title = JsonUtil.GetStr(src, "title", "").Trim();
                if (string.IsNullOrEmpty(uri) || (!uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (seenUrls.Add(uri))
                {
                    if (string.IsNullOrEmpty(title)) title = uri;
                    sourceLines.Add("- [" + title.Replace("[", "(").Replace("]", ")") + "](" + uri + ")");
                }
            }
        }
    }
}
