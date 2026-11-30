using System;
using System.Collections.Generic;
using Gdterm.Terminal;

namespace Gdterm.Tests.Terminal
{
    public static class TerminalSearchEngineTests
    {
        public static void Run()
        {
            SearchesEverySuppliedHistoryLine();
            NavigationWrapsInBothDirections();
            UntrustedSearchAndExport();
        }

        private static void UntrustedSearchAndExport()
        {
            var engine = new TerminalSearchEngine(new List<string> { "hit", new string('a', 10000) + "!" });
            Assert.Equal(0, engine.Search("hit|^(a+)+$", useRegex: true), "pathological regex stops without partial results");
            Assert.True(engine.LastError != null && engine.Current == null, "timeout is visible and clears stale selection");
            Assert.Equal(0, engine.Search("[", useRegex: true), "invalid regex does not crash caller");
            Assert.True(engine.LastError != null, "invalid expression reports an error");
            Assert.Equal(1, engine.Search("hit"), "valid search recovers after a failed expression");
            Assert.True(engine.LastError == null, "successful search clears the old error");
            string html = TerminalBufferExport.ExportAsHtml(new List<string> { "<script>attack</script>", null }, "<img src=x onerror=attack()>");
            Assert.True(!html.Contains("<img") && !html.Contains("<script>"), "export escapes remote hostname and output");
            Assert.True(html.Contains("&lt;img") && html.Contains("&lt;script&gt;"), "escaped export preserves literal text");
        }

        private static void SearchesEverySuppliedHistoryLine()
        {
            var lines = new List<string>();
            for (int i = 0; i < 700; i++) lines.Add("line-" + i);
            lines[620] = "needle far back";
            var engine = new TerminalSearchEngine(lines);

            Assert.Equal(1, engine.Search("needle"), "search includes lines beyond the former 500-line UI slice");
            Assert.Equal(620, engine.Results[0].LineIndex, "search result preserves the absolute history line");
        }

        private static void NavigationWrapsInBothDirections()
        {
            var engine = new TerminalSearchEngine(new List<string> { "hit 1", "none", "hit 2" });
            engine.Search("hit");
            Assert.Equal(0, engine.CurrentIndex, "search begins on the first result");
            Assert.Equal(2, engine.Next().LineIndex, "next moves to the second result line");
            Assert.Equal(0, engine.Next().LineIndex, "next wraps to the first result");
            Assert.Equal(2, engine.Previous().LineIndex, "previous wraps to the last result line");
        }
    }
}
