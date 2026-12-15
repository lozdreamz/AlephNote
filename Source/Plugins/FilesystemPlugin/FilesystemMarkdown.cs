using System;
using System.IO;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace AlephNote.Plugins.Filesystem
{
	internal static class FilesystemMarkdown
	{
		private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

		public static byte[] Write(string title, string body)
		{
			using (var writer = new StringWriter { NewLine = "\n" })
			{
				var yaml = new Emitter(writer);
				yaml.Emit(new StreamStart());
				yaml.Emit(new DocumentStart());
				yaml.Emit(new MappingStart());
				yaml.Emit(new Scalar("title"));
				yaml.Emit(new Scalar(AnchorName.Empty, TagName.Empty, title, ScalarStyle.DoubleQuoted, false, true));
				yaml.Emit(new MappingEnd());
				yaml.Emit(new DocumentEnd(true));
				yaml.Emit(new StreamEnd());

				return Utf8.GetBytes("---\n" + writer.ToString().TrimEnd('\r', '\n') + "\n---\n" + body);
			}
		}

		public static void Read(byte[] bytes, string path, out string title, out string body)
		{
			try
			{
				var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
				var markdown = Utf8.GetString(bytes, offset, bytes.Length - offset);
				var headerStart = markdown.IndexOf('\n') + 1;
				if (headerStart == 0 || !IsDelimiter(markdown, 0, headerStart - 1))
					throw new FormatException("Expected an opening front matter delimiter.");

				for (var start = headerStart; start < markdown.Length;)
				{
					var end = markdown.IndexOf('\n', start);
					if (end < 0) end = markdown.Length;
					if (IsDelimiter(markdown, start, end))
					{
						title = ReadTitle(markdown.Substring(headerStart, start - headerStart));
						body = end == markdown.Length ? string.Empty : markdown.Substring(end + 1);
						return;
					}
					start = end + 1;
				}

				throw new FormatException("Expected a closing front matter delimiter.");
			}
			catch (Exception e) when (e is YamlException || e is FormatException || e is DecoderFallbackException)
			{
				throw new IOException($"Invalid Markdown note '{path}': {e.Message}", e);
			}
		}

		private static bool IsDelimiter(string text, int start, int end)
		{
			return text.Substring(start, end - start).TrimEnd(' ', '\t', '\r') == "---";
		}

		private static string ReadTitle(string header)
		{
			using (var reader = new StringReader(header))
			{
				var parser = new Parser(reader);
				parser.Consume<StreamStart>();
				parser.Consume<DocumentStart>();
				parser.Consume<MappingStart>();
				var key = parser.Consume<Scalar>();
				var value = parser.Consume<Scalar>();
				if (key.Value != "title" || !key.Tag.IsEmpty || !value.Tag.IsEmpty ||
				    (value.Style == ScalarStyle.Plain && value.Value.Length == 0))
					throw new FormatException("Expected a single title field with a text value.");

				parser.Consume<MappingEnd>();
				parser.Consume<DocumentEnd>();
				parser.Consume<StreamEnd>();
				return value.Value;
			}
		}
	}
}
