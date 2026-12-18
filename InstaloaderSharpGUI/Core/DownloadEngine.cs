using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using InstaloaderSharp;
using InstaloaderSharp.Util;
using InstaloaderSharpGUI.UI;
using ExitCode = InstaloaderSharp.Program.ExitCode;

namespace InstaloaderSharpGUI.Core
{
    public sealed class JobFinishedEventArgs : EventArgs
    {
        public ExitCode ExitCode;
        public TimeSpan Elapsed;
        public string Message;
    }

    /// <summary>
    /// Runs a download on a background thread by driving the InstaloaderSharp library directly
    /// (Instaloader + Program.MainImpl), the same way InstaloaderSharp.exe does after parsing its arguments.
    /// </summary>
    internal sealed class DownloadEngine
    {
        private readonly SynchronizationContext _ui;
        private Thread _thread;
        private volatile bool _stopRequested;

        public DownloadEngine()
        {
            _ui = SynchronizationContext.Current ?? new SynchronizationContext();
        }

        public bool IsRunning { get { return _thread != null && _thread.IsAlive; } }
        public bool StopRequested { get { return _stopRequested; } }

        /// <summary>Raised on the UI thread when the job ends.</summary>
        public event EventHandler<JobFinishedEventArgs> Finished;

        /// <summary>Asks the user for input on the UI thread: (message, isPassword) → answer or null when cancelled.</summary>
        public Func<string, bool, string> Prompt;

        public void Start(JobOptions options, string password)
        {
            if (IsRunning)
                throw new InvalidOperationException("A download is already running.");
            JobOptions o = options.Clone();
            _stopRequested = false;
            _thread = new Thread(() => Run(o, password)) { IsBackground = true, Name = "InstaloaderSharp download" };
            _thread.Start();
        }

        /// <summary>Requests a graceful stop, like pressing Ctrl+C in the console (resume information is saved).</summary>
        public void Stop()
        {
            if (!IsRunning)
                return;
            _stopRequested = true;
            Interrupt.Raise();
        }

        /// <summary>Prompts on the UI thread, blocking the worker until the user answers.</summary>
        public string PromptOnUi(string message, bool password)
        {
            string answer = null;
            Func<string, bool, string> p = Prompt;
            if (p == null)
                return null;
            _ui.Send(_ => answer = p(message, password), null);
            return answer;
        }

        private static void ClearPendingInterrupt()
        {
            try
            {
                Interrupt.Check();
            }
            catch (KeyboardInterruptException)
            {
            }
        }

        private void Run(JobOptions o, string password)
        {
            var sw = Stopwatch.StartNew();
            string previousDir = Environment.CurrentDirectory;
            ExitCode code = ExitCode.UnexpectedError;
            string message = null;
            try
            {
                ClearPendingInterrupt();
                if (o.PreventSleep)
                    Native.PreventSleep(true);
                string outDir = Path.GetFullPath(o.OutputDir.Trim());
                Directory.CreateDirectory(outDir);
                // InstaloaderSharp writes relative to the working directory, exactly like the console program.
                Environment.CurrentDirectory = outDir;
                ConsoleRouter.App(string.Format("▶ Starting download into {0}", outDir));
                ConsoleRouter.App("  Equivalent command: " + o.ToCommandLine());
                code = Execute(o, password, out message);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Unexpected error: " + e);
                message = e.Message;
                code = ExitCode.UnexpectedError;
            }
            finally
            {
                try
                {
                    Environment.CurrentDirectory = previousDir;
                }
                catch (Exception)
                {
                }
                if (o.PreventSleep)
                    Native.PreventSleep(false);
                ClearPendingInterrupt();
            }
            sw.Stop();
            var args = new JobFinishedEventArgs { ExitCode = code, Elapsed = sw.Elapsed, Message = message };
            _ui.Post(_ =>
            {
                var h = Finished;
                if (h != null)
                    h(this, args);
            }, null);
        }

        /// <summary>Mirrors InstaloaderSharp.Program.MainWithArgs, with the GUI handling login prompts.</summary>
        private ExitCode Execute(JobOptions o, string password, out string message)
        {
            message = null;
            ExitCode exitCode;
            try
            {
                if (!o.LoggedInMode && o.Stories)
                {
                    Console.Error.WriteLine("Login is required to download stories.");
                    o.Stories = false;
                }
                if (o.Targets.Contains(":feed-all") || o.Targets.Contains(":feed-liked"))
                    throw new InvalidArgumentException(":feed-all and :feed-liked were removed. Use :feed as target and " +
                                                       "eventually --post-filter=viewer_has_liked.");
                if (!o.Captions && (JobOptions.NullIfBlank(o.PostMetadataTxt) != null || JobOptions.NullIfBlank(o.StoryitemMetadataTxt) != null))
                    throw new InvalidArgumentException("--no-captions and --post-metadata-txt or --storyitem-metadata-txt " +
                                                       "given; That contradicts.");
                if (!o.Pictures && o.FastUpdate)
                    throw new InvalidArgumentException("--no-pictures and --fast-update cannot be used together.");

                string err;
                long? count = o.ParseCount(out err);
                if (err != null)
                    throw new InvalidArgumentException(err);
                err = JobOptions.ValidateSlide(o.Slide);
                if (err != null)
                    throw new InvalidArgumentException(err);

                Instaloader loader = Library.CreateLoader(o);
                try
                {
                    Library.SignIn(loader, o, password, PromptOnUi);
                    exitCode = InstaloaderSharp.Program.MainImpl(
                        loader,
                        new List<string>(o.Targets),
                        username: null,
                        password: null,
                        sessionfile: o.Mode == LoginMode.Login ? o.EffectiveSessionFile : null,
                        downloadProfilePic: o.ProfilePic,
                        downloadPosts: o.Posts,
                        downloadStories: o.Stories,
                        downloadHighlights: o.Highlights,
                        downloadTagged: o.Tagged,
                        downloadReels: o.Reels,
                        downloadIgtv: o.Igtv,
                        fastUpdate: o.FastUpdate,
                        latestStampsFile: o.EffectiveStampsFile,
                        maxCount: count,
                        postFilterStr: JobOptions.NullIfBlank(o.PostFilter),
                        storyitemFilterStr: JobOptions.NullIfBlank(o.StoryitemFilter),
                        browser: null,
                        cookiefile: null);
                }
                finally
                {
                    loader.Close();
                }
                if (loader.HasStoredErrors && exitCode == ExitCode.Success)
                    exitCode = ExitCode.NonFatalError;
            }
            catch (KeyboardInterruptException)
            {
                Console.Error.WriteLine("\nInterrupted by user.");
                exitCode = ExitCode.UserAborted;
            }
            catch (InvalidArgumentException err)
            {
                Console.Error.WriteLine(err.Message);
                message = err.Message;
                exitCode = ExitCode.InitFailure;
            }
            catch (LoginException err)
            {
                Console.Error.WriteLine(err.Message);
                message = err.Message;
                exitCode = ExitCode.LoginFailure;
            }
            catch (InstaloaderException err)
            {
                Console.Out.WriteLine("Fatal error: {0}", err.Message);
                message = err.Message;
                exitCode = ExitCode.UnexpectedError;
            }
            return exitCode;
        }
    }

    /// <summary>
    /// Interprets InstaloaderSharp's console output to drive progress bars and counters.
    /// </summary>
    internal sealed class ActivityTracker
    {
        private static readonly Regex ProfileRx = new Regex(@"^\[\s*(\d+)/\s*(\d+)\]\s+Downloading profile (\S+)");
        private static readonly Regex CountRx = new Regex(@"^\[\s*(\d+)/\s*(\d+)\]\s");
        private static readonly Regex OpenCountRx = new Regex(@"^\[\s*(\d+)\]\s");
        private static readonly Regex RetrievingRx = new Regex(@"^(Retrieving .+?)(?:\.\.\.|\.)?\s*$");
        // Counted steps rather than items, e.g. "[3/9] Retrieving highlights "Travel" from profile natgeo",
        // "[1/2] Retrieving stories from profile natgeo." (or "[  1] ..." without a total) and, since InstaloaderSharp
        // 1.1.7, "[4/9] Highlights "Club" from profile natgeo are only for its subscribers, skipped". File names
        // cannot contain '"', so an item is never mistaken for a highlight.
        private static readonly Regex StepRx = new Regex(@"^\[\s*(\d+)(?:/\s*(\d+))?\]\s+(?:Downloading profile |Retrieving |Highlights "")");
        private static readonly Regex CountedRetrievingRx = new Regex(@"^\[\s*(\d+)(?:/\s*(\d+))?\]\s+(Retrieving .+?|Highlights "".+?)(?:\.\.\.|\.)?\s*$");

        private const string SummaryHeader = "Errors or warnings occurred:";

        // Notes that InstaloaderSharp prints while it retries a request. They are not repeated at the end and do not
        // change the exit code; if the request fails for good, its error follows separately.
        private const string RetryingSuffix = "[retrying; skip with ^C]";
        private const string RetryShorterPage = "HTTP Error 400 (Bad Request) on GraphQL Query. Retrying with shorter page length.";
        // On "429 Too Many Requests": the requests per type, this text wrapped into lines, and the time of the retry.
        private const string RateLimitHeader = "Number of requests within last ";
        private const string TooManyRequestsText =
            "Instagram responded with HTTP error \"429 - Too Many Requests\". Please do not run multiple instances of " +
            "Instaloader in parallel or within short sequence. Also, do not use any Instagram App while Instaloader is running.";
        private const string RetryTime = "The request will be retried in ";
        private static readonly Regex RequestCountRx = new Regex(@"^(?:\*\s+)?[^:]+:(?:\s+\d+)+$");

        private string _line = "";
        // Errors and warnings that have not been repeated in a summary, and how often each occurred.
        private readonly Dictionary<string, int> _unrepeated = new Dictionary<string, int>();
        private bool _inSummary;
        private bool _inRateLimitNote;

        public long Item;
        public long ItemTotal;          // 0 = unknown
        public long ProfileIndex;
        public long ProfileTotal;
        public long Processed;          // posts / story items started
        public long Existing;           // files that were already downloaded
        public long Errors;
        public long Warnings;
        public string Phase = "";
        public string CurrentItem = "";
        public bool Changed;

        public void Reset()
        {
            _line = "";
            Item = ItemTotal = ProfileIndex = ProfileTotal = Processed = Existing = Errors = Warnings = 0;
            Phase = CurrentItem = "";
            _unrepeated.Clear();
            _inSummary = _inRateLimitNote = false;
            Changed = true;
        }

        public void Feed(string text, LogKind kind)
        {
            if (kind == LogKind.Error || kind == LogKind.Warning)
            {
                foreach (string l in text.Split('\n'))
                {
                    string t = l.Trim();
                    if (t.Length == 0 || IsRetryNote(t) || IsRepeated(t))
                        continue;
                    if (kind == LogKind.Warning) Warnings++; else Errors++;
                }
                Changed = true;
                return;
            }
            if (kind != LogKind.Output)
                return;
            _inSummary = _inRateLimitNote = false;
            int start = 0;
            while (start <= text.Length)
            {
                int nl = text.IndexOf('\n', start);
                string piece = nl >= 0 ? text.Substring(start, nl - start) : text.Substring(start);
                bool fresh = _line.Length == 0;
                _line += piece;
                if (fresh || piece.Length > 0)
                    InspectPartial(fresh);
                if (nl < 0)
                    break;
                InspectComplete(_line.TrimEnd('\r'));
                _line = "";
                start = nl + 1;
            }
        }

        /// <summary>Whether a line of the error output is a note about a request that is retried.</summary>
        private bool IsRetryNote(string line)
        {
            if (line.EndsWith(RetryingSuffix, StringComparison.Ordinal) || line == "[skipped by user]" || line == RetryShorterPage)
                return true;
            if (line.StartsWith(RateLimitHeader, StringComparison.Ordinal))
            {
                _inRateLimitNote = true;
                return true;
            }
            if (!_inRateLimitNote)
                return false;
            if (line.StartsWith(RetryTime, StringComparison.Ordinal))
            {
                _inRateLimitNote = false;
                return true;
            }
            if (RequestCountRx.IsMatch(line) || TooManyRequestsText.Contains(line))
                return true;
            _inRateLimitNote = false;
            return false;
        }

        /// <summary>
        /// Whether a line of the error output is the header of the summary that the library prints when it is done, or
        /// one of the errors and warnings that it repeats there. Only lines that occurred before are repeats: an
        /// unexpected error can follow the summary, and a look-up can print its own during a download.
        /// </summary>
        private bool IsRepeated(string line)
        {
            if (line == SummaryHeader)
            {
                _inSummary = true;
                return true;
            }
            int count;
            _unrepeated.TryGetValue(line, out count);
            if (_inSummary && count > 0)
            {
                _unrepeated[line] = count - 1;
                return true;
            }
            _inSummary = false;
            _unrepeated[line] = count + 1;
            return false;
        }

        private void InspectPartial(bool fresh)
        {
            // Item counters are printed before the item finishes; react to them as soon as they appear.
            // Counted steps (profiles, highlights, stories) are not items.
            if (fresh && StepRx.IsMatch(_line))
                return;
            Match m = CountRx.Match(_line);
            if (fresh && m.Success)
            {
                Item = long.Parse(m.Groups[1].Value);
                ItemTotal = long.Parse(m.Groups[2].Value);
                Processed++;
                Changed = true;
                return;
            }
            m = OpenCountRx.Match(_line);
            if (fresh && m.Success)
            {
                Item = long.Parse(m.Groups[1].Value);
                ItemTotal = 0;
                Processed++;
                Changed = true;
            }
        }

        private void InspectComplete(string line)
        {
            Match m = ProfileRx.Match(line);
            if (m.Success)
            {
                ProfileIndex = long.Parse(m.Groups[1].Value);
                ProfileTotal = long.Parse(m.Groups[2].Value);
                Phase = "Downloading profile " + m.Groups[3].Value;
                Item = 0;
                ItemTotal = 0;
                Changed = true;
                return;
            }
            m = CountedRetrievingRx.Match(line);
            if (m.Success)
            {
                Phase = m.Groups[3].Value + (m.Groups[2].Success
                    ? string.Format(" ({0} of {1})", m.Groups[1].Value, m.Groups[2].Value)
                    : "");
                Item = 0;
                ItemTotal = 0;
                Changed = true;
                return;
            }
            if (CountRx.IsMatch(line) || OpenCountRx.IsMatch(line))
            {
                string rest = Regex.Replace(line, @"^\[[^\]]*\]\s*", "");
                if (rest.Contains(" exists"))
                    Existing++;
                CurrentItem = rest.Length > 160 ? rest.Substring(0, 160) + "…" : rest;
                Changed = true;
                return;
            }
            m = RetrievingRx.Match(line);
            if (m.Success)
            {
                Phase = m.Groups[1].Value;
                Item = 0;
                ItemTotal = 0;
                Changed = true;
                return;
            }
            if (line.StartsWith("Logged in as ") || line.StartsWith("Downloading stories") || line.StartsWith("Loaded session"))
            {
                Phase = line.TrimEnd('.');
                Changed = true;
            }
        }
    }
}
