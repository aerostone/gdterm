using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Gdterm.Core;

namespace Gdterm.Terminal.Transfer
{
    /// <summary>A bounded POSIX shell command for the current, possibly nested SSH shell.</summary>
    public static class PortableDownloadCommand
    {
        public static string Build(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException(L10n.T("请输入远端文件路径。"));
            foreach (char ch in path)
                if (char.IsControl(ch)) throw new ArgumentException(L10n.T("文件路径不能包含换行或控制字符。"));
            string payload;
            using (var source = typeof(PortableDownloadCommand).Assembly.GetManifestResourceStream("Gdterm.PortableSz"))
            using (var buffer = new MemoryStream())
            {
                if (source == null) throw new InvalidOperationException("Missing embedded portable sender");
                using (var gzip = new GZipStream(buffer, CompressionMode.Compress, true)) source.CopyTo(gzip);
                payload = Convert.ToBase64String(buffer.ToArray());
            }
            string python = "import base64,zlib;exec(zlib.decompress(base64.b64decode('" + payload + "'),31))";
            string script = "case \"$1\" in '~/'*) set -- \"$HOME/${1#??}\";; -*) set -- \"./$1\";; esac; "
                + "if [ -n \"${TMUX-}${STY-}\" ]; then printf '%s\\n' "
                + Quote(L10n.T("请退出 tmux/screen，回到普通 SSH shell 后重试下载。")) + "; exit 1; fi; "
                + "if [ ! -f \"$1\" ] || [ ! -r \"$1\" ]; then printf '%s\\n' "
                + Quote(L10n.T("文件不存在、不是普通文件或没有读取权限。")) + "; exit 1; fi; "
                + "if command -v sz >/dev/null 2>&1; then exec sz -b -- \"$1\"; "
                + "elif command -v python3 >/dev/null 2>&1; then exec python3 -c " + Quote(python) + " \"$1\"; "
                + "else printf '%s\\n' " + Quote(L10n.T("当前主机没有 sz 或 Python 3，无法免安装下载。")) + "; exit 1; fi";
            string command = "sh -c " + Quote(script) + " gdterm " + Quote(path) + "\r";
            // Linux N_TTY canonical input allows 4096 bytes, including the line terminator.
            if (Encoding.UTF8.GetByteCount(command) > 4000)
                throw new ArgumentException(L10n.T("文件路径过长，请先 cd 到文件目录，再使用短文件名下载。"));
            return command;
        }

        private static string Quote(string value) { return "'" + value.Replace("'", "'\"'\"'") + "'"; }
    }
}
