using InstaloaderSharpGUI.Core;
using InstaloaderSharpGUI.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InstaloaderSharpGUI.Tests
{
    /// <summary>Reading progress from InstaloaderSharp's console output (formats as printed by the library).</summary>
    [TestClass]
    public class ActivityTrackerTests
    {
        private static ActivityTracker Feed(params string[] output)
        {
            var t = new ActivityTracker();
            foreach (string s in output)
                t.Feed(s, LogKind.Output);
            return t;
        }

        [TestMethod]
        public void ProfileProgress()
        {
            ActivityTracker t = Feed("[2/5] Downloading profile natgeo\n");
            Assert.AreEqual(2, t.ProfileIndex);
            Assert.AreEqual(5, t.ProfileTotal);
            Assert.AreEqual("Downloading profile natgeo", t.Phase);
            Assert.AreEqual(0, t.Processed, "a profile line is not an item");
        }

        [TestMethod]
        public void ItemCounterIsReadBeforeTheLineEnds()
        {
            // The library prints "[  1/120] " first and the rest of the line when the item is done.
            var t = new ActivityTracker();
            t.Feed("[  1/120] ", LogKind.Output);
            Assert.AreEqual(1, t.Item);
            Assert.AreEqual(120, t.ItemTotal);
            Assert.AreEqual(1, t.Processed);
            Assert.IsTrue(t.Changed);

            t.Feed("natgeo\\2024-01-01_00-00-00_UTC.jpg ", LogKind.Output);
            t.Feed("json \n", LogKind.Output);
            Assert.AreEqual(1, t.Processed, "the same item is counted once");
            Assert.AreEqual("natgeo\\2024-01-01_00-00-00_UTC.jpg json", t.CurrentItem.Trim());
        }

        [TestMethod]
        public void ItemsWithoutTotal()
        {
            // Hashtags, the feed etc. have no known total: "[  3] ".
            ActivityTracker t = Feed("[  1] a.jpg\n", "[  2] b.jpg\n", "[  3] ");
            Assert.AreEqual(3, t.Item);
            Assert.AreEqual(0, t.ItemTotal);
            Assert.AreEqual(3, t.Processed);
        }

        [TestMethod]
        public void CountsAlreadyDownloadedFiles()
        {
            ActivityTracker t = Feed("[1/3] natgeo\\a.jpg exists natgeo\\a.json.xz exists\n",
                                     "[2/3] natgeo\\b.jpg json\n",
                                     "[3/3] natgeo\\c.mp4 exists\n");
            Assert.AreEqual(3, t.Processed);
            Assert.AreEqual(2, t.Existing, "counted per item, not per file");
        }

        [TestMethod]
        public void PhaseFromRetrievingMessages()
        {
            Assert.AreEqual("Retrieving posts from profile natgeo", Feed("Retrieving posts from profile natgeo.\n").Phase);
            Assert.AreEqual("Retrieving pictures with hashtag #sunset", Feed("Retrieving pictures with hashtag #sunset...\n").Phase);
            Assert.AreEqual("Logged in as someone", Feed("Logged in as someone.\n").Phase);
            Assert.AreEqual("Downloading stories", Feed("Downloading stories\n").Phase);
        }

        [TestMethod]
        public void CountedHighlightsAreStepsNotItems()
        {
            // InstaloaderSharp 1.0.6+ counts highlights: "[3/9] Retrieving highlights "..." from profile ...".
            ActivityTracker t = Feed("[1/1] Downloading profile natgeo\n",
                                     "[1/3] Retrieving highlights \"Travel\" from profile natgeo\n",
                                     "[ 1/12] ", "natgeo\\a.jpg json\n",
                                     "[ 2/12] ", "natgeo\\b.jpg exists\n",
                                     "[2/3] Retrieving highlights \"Food\" from profile natgeo\n");
            Assert.AreEqual(2, t.Processed, "only the story items are items");
            Assert.AreEqual(1, t.Existing);
            Assert.AreEqual("Retrieving highlights \"Food\" from profile natgeo (2 of 3)", t.Phase);
            Assert.AreEqual(0, t.Item, "a new highlight starts a new list of items");
            Assert.AreEqual(0, t.ItemTotal);
            Assert.AreEqual(1, t.ProfileTotal, "profile progress is kept");

            // The item counter of the new highlight follows.
            t.Feed("[ 1/4] ", LogKind.Output);
            Assert.AreEqual(1, t.Item);
            Assert.AreEqual(4, t.ItemTotal);
            Assert.AreEqual(3, t.Processed);
        }

        [TestMethod]
        public void SkippedSubscriberHighlightsAreStepsNotItems()
        {
            // InstaloaderSharp 1.1.7+ skips highlights that are only for subscribers with a counted line of its own.
            ActivityTracker t = Feed("[1/1] Downloading profile natgeo\n",
                                     "[1/3] Retrieving highlights \"Travel\" from profile natgeo\n",
                                     "[1/2] ", "natgeo\\a.jpg\n",
                                     "[2/3] Highlights \"Club\" from profile natgeo are only for its subscribers, skipped\n");
            Assert.AreEqual(1, t.Processed, "the skipped highlight is not an item");
            Assert.AreEqual("Highlights \"Club\" from profile natgeo are only for its subscribers, skipped (2 of 3)", t.Phase);
            Assert.AreEqual(0, t.Item);
            Assert.AreEqual(0, t.ItemTotal);

            t.Feed("[3/3] Retrieving highlights \"Food\" from profile natgeo\n", LogKind.Output);
            t.Feed("[1/4] ", LogKind.Output);
            Assert.AreEqual("Retrieving highlights \"Food\" from profile natgeo (3 of 3)", t.Phase);
            Assert.AreEqual(1, t.Item);
            Assert.AreEqual(4, t.ItemTotal);
            Assert.AreEqual(2, t.Processed);
        }

        [TestMethod]
        public void CountedStoriesAreStepsNotItems()
        {
            // Stories of several profiles: "[1/2] Retrieving stories from profile ...", and for :stories "[  1] ...".
            ActivityTracker t = Feed("Downloading stories\n",
                                     "[1/2] Retrieving stories from profile natgeo.\n",
                                     "[1/3] ", "natgeo\\s1.jpg\n");
            Assert.AreEqual(1, t.Processed);
            Assert.AreEqual("Retrieving stories from profile natgeo (1 of 2)", t.Phase);

            t = Feed("Retrieving all visible stories...\n", "[  1] Retrieving stories from profile natgeo.\n", "[1/5] ");
            Assert.AreEqual(1, t.Processed, "the story's first item, not the profile line");
            Assert.AreEqual("Retrieving stories from profile natgeo", t.Phase);
            Assert.AreEqual(5, t.ItemTotal);
        }

        [TestMethod]
        public void NewPhaseResetsTheItemCounter()
        {
            ActivityTracker t = Feed("[5/9] x.jpg\n", "Retrieving reels videos for profile natgeo.\n");
            Assert.AreEqual(0, t.Item);
            Assert.AreEqual(0, t.ItemTotal);
            Assert.AreEqual(1, t.Processed, "totals are kept");
        }

        [TestMethod]
        public void LongItemTextIsShortened()
        {
            ActivityTracker t = Feed("[1/1] " + new string('x', 300) + "\n");
            Assert.AreEqual(161, t.CurrentItem.Length);
            StringAssert.EndsWith(t.CurrentItem, "…");
        }

        [TestMethod]
        public void CountsErrorsAndWarningsPerLine()
        {
            var t = new ActivityTracker();
            t.Feed("natgeo: Invalid username\nsecond error\n", LogKind.Error);
            t.Feed("Warning: something\n", LogKind.Warning);
            Assert.AreEqual(2, t.Errors);
            Assert.AreEqual(1, t.Warnings);
        }

        [TestMethod]
        public void RepeatedErrorsInTheSummaryAreNotCountedAgain()
        {
            // Regression: every error was counted twice, when it occurred and in the summary at the end.
            var t = new ActivityTracker();
            t.Feed("natgeo: Invalid username\r\n", LogKind.Error);
            t.Feed("Warning: something\r\n", LogKind.Warning);
            t.Feed("same error\r\nsame error\r\n", LogKind.Error);
            t.Feed("\nErrors or warnings occurred:\r\nnatgeo: Invalid username\r\n", LogKind.Error);
            t.Feed("Warning: something\r\n", LogKind.Warning);
            t.Feed("same error\r\nsame error\r\n", LogKind.Error);
            Assert.AreEqual(3, t.Errors, "errors that occur twice count twice");
            Assert.AreEqual(1, t.Warnings);
        }

        [TestMethod]
        public void ErrorsAfterTheSummaryAreCounted()
        {
            // An unexpected error is only reported after the library has printed its summary.
            var t = new ActivityTracker();
            t.Feed("first\n\nErrors or warnings occurred:\nfirst\nUnexpected error: second\nfirst\n", LogKind.Error);
            Assert.AreEqual(3, t.Errors);

            t.Reset();
            t.Feed("first\n\nErrors or warnings occurred:\nfirst\nfirst\n", LogKind.Error);
            Assert.AreEqual(2, t.Errors, "an error is repeated as often as it occurred");

            t.Reset();
            t.Feed("first\nnot repeated\n\nErrors or warnings occurred:\nfirst\na new error\nnot repeated\n", LogKind.Error);
            Assert.AreEqual(4, t.Errors, "a new error ends the summary");
        }

        [TestMethod]
        public void SummaryOfALookUpDoesNotHideErrorsOfTheDownload()
        {
            var t = new ActivityTracker();
            t.Feed("429 Too Many Requests\n\nErrors or warnings occurred:\n", LogKind.Error);
            t.Feed("[ 1/12] ", LogKind.Output);
            t.Feed("429 Too Many Requests\n", LogKind.Error);
            Assert.AreEqual(2, t.Errors, "the download continued, so this is not the summary anymore");
        }

        [TestMethod]
        public void ResetForgetsTheErrorsOfThePreviousDownload()
        {
            var t = new ActivityTracker();
            t.Feed("an error\n\nErrors or warnings occurred:\n", LogKind.Error);
            t.Reset();
            t.Feed("an error\n", LogKind.Error);
            Assert.AreEqual(1, t.Errors, "the summary of the previous download has ended");

            t.Reset();
            t.Feed("Errors or warnings occurred:\nan error\n", LogKind.Error);
            Assert.AreEqual(1, t.Errors, "the error has not occurred in this download");
        }

        [TestMethod]
        public void RetryNotesAreNotErrors()
        {
            // Regression: a download whose request was retried successfully ended with errors.
            var t = new ActivityTracker();
            t.Feed("JSON Query to api/graphql: 500 Internal Server Error when accessing https://www.instagram.com/api/graphql " +
                   "[retrying; skip with ^C]\r\n", LogKind.Error);
            t.Feed("HTTP Error 400 (Bad Request) on GraphQL Query. Retrying with shorter page length.\r\n", LogKind.Error);
            Assert.AreEqual(0, t.Errors);

            // Skipping a retry with ^C: the note is not an error, the failed request is.
            t.Feed("[skipped by user]\r\n-BlWFBJxhBtI: JSON Query to api/graphql: 500 Internal Server Error\r\n", LogKind.Error);
            Assert.AreEqual(1, t.Errors);
        }

        [TestMethod]
        public void TooManyRequestsNotesAreNotErrors()
        {
            var t = new ActivityTracker();
            t.Feed("Number of requests within last 10/11/20/22/30/60 minutes grouped by type:\r\n" +
                   " *                            other:    3    3    3    3    3    3\r\n" +
                   "      d6f4427fbe92d846298cf93df0b937d3:    1    1    1    1    1    1\r\n" +
                   "Instagram responded with HTTP error \"429 - Too Many Requests\". Please\r\n" +
                   "do not run multiple instances of Instaloader in parallel or within\r\n" +
                   "short sequence. Also, do not use any Instagram App while Instaloader is\r\n" +
                   "running.\r\n" +
                   "The request will be retried in 9 minutes, at 14:32.\r\n", LogKind.Error);
            Assert.AreEqual(0, t.Errors);

            // The notes end with the time of the retry, or when something else follows.
            t.Feed("other: 3\r\nrunning.\r\n", LogKind.Error);
            Assert.AreEqual(2, t.Errors);
            t.Feed("Number of requests within last 10/11/20/22/30/60 minutes grouped by type:\r\n", LogKind.Error);
            t.Feed("[ 1/12] ", LogKind.Output);
            t.Feed("other: 3\r\n", LogKind.Error);
            Assert.AreEqual(3, t.Errors);
            t.Feed("Number of requests within last 10/11/20/22/30/60 minutes grouped by type:\r\na real error\r\nother: 3\r\n", LogKind.Error);
            Assert.AreEqual(5, t.Errors);
            t.Feed("Number of requests within last 10/11/20/22/30/60 minutes grouped by type:\r\n", LogKind.Error);
            t.Reset();
            t.Feed("other: 3\r\n", LogKind.Error);
            Assert.AreEqual(1, t.Errors);
        }

        [TestMethod]
        public void IgnoresMessagesFromTheGui()
        {
            var t = new ActivityTracker();
            t.Feed("[1/2] not from the library\n", LogKind.App);
            Assert.AreEqual(0, t.Processed);
            Assert.IsFalse(t.Changed);
        }

        [TestMethod]
        public void ResetClearsEverything()
        {
            ActivityTracker t = Feed("[1/2] Downloading profile a\n", "[1/3] a.jpg exists\n");
            t.Feed("oops\n", LogKind.Error);
            t.Reset();
            Assert.AreEqual(0, t.ProfileIndex + t.ProfileTotal + t.Item + t.ItemTotal + t.Processed + t.Existing + t.Errors + t.Warnings);
            Assert.AreEqual("", t.Phase);
            Assert.AreEqual("", t.CurrentItem);
            // A partial line from before the reset must not be continued.
            t.Feed("[ 4/4] ", LogKind.Output);
            Assert.AreEqual(1, t.Processed);
        }
    }
}
