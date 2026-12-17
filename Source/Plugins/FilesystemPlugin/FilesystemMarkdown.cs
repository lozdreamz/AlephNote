using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace AlephNote.Plugins.Filesystem
{
	internal static class FilesystemMarkdown
	{
		private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

		public static byte[] Write(string title, string body, ICollection<string> tags)
		{
			using (var writer = new StringWriter())
			{
				var yaml = new Emitter(writer, EmitterSettings.Default.WithNewLine("\n").WithIndentedSequences());
				yaml.Emit(new StreamStart());
				yaml.Emit(new DocumentStart());
				yaml.Emit(new MappingStart());
				yaml.Emit(new Scalar("title"));
				yaml.Emit(QuotedScalar(title));
				if (tags.Count > 0)
				{
					yaml.Emit(new Scalar("tags"));
					yaml.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, true, SequenceStyle.Block));
					foreach (var tag in tags) yaml.Emit(QuotedScalar(tag));
					yaml.Emit(new SequenceEnd());
				}
				yaml.Emit(new MappingEnd());
				yaml.Emit(new DocumentEnd(true));
				yaml.Emit(new StreamEnd());

				return Utf8.GetBytes("---\n" + writer.ToString().TrimEnd('\r', '\n') + "\n---\n" + body);
			}
		}

		private static Scalar QuotedScalar(string value)
		{
			return new Scalar(AnchorName.Empty, TagName.Empty, value, ScalarStyle.DoubleQuoted, false, true);
		}

		public static void Read(byte[] bytes, string path, out string title, out string body, out IReadOnlyList<string> tags)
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
						ReadHeader(markdown.Substring(headerStart, start - headerStart), out title, out tags);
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

		private static void ReadHeader(string header, out string title, out IReadOnlyList<string> tags)
		{
			title = null;
			tags = null;

			using (var reader = new StringReader(header))
			{
				var parser = new Parser(reader);
				parser.Consume<StreamStart>();
				parser.Consume<DocumentStart>();
				parser.Consume<MappingStart>();

				while (!parser.TryConsume<MappingEnd>(out _))
				{
					var key = parser.Consume<Scalar>();
					if (!key.Tag.IsEmpty)
						throw new FormatException("Expected an untyped front matter field name.");

					switch (key.Value)
					{
						case "title" when title == null:
							var value = parser.Consume<Scalar>();
							if (!value.Tag.IsEmpty || (value.Style == ScalarStyle.Plain && value.Value.Length == 0))
								throw new FormatException("Expected a title field with a text value.");
							title = value.Value;
							break;
						case "tags" when tags == null:
							tags = ReadTags(parser);
							break;
						default:
							throw new FormatException($"Unexpected or duplicate front matter field '{key.Value}'.");
					}
				}

				parser.Consume<DocumentEnd>();
				parser.Consume<StreamEnd>();
				if (title == null)
					throw new FormatException("Expected a title field with a text value.");
				tags = tags ?? Array.Empty<string>();
			}
		}

		private static IReadOnlyList<string> ReadTags(IParser parser)
		{
			if (!parser.TryConsume<SequenceStart>(out var sequence) || !sequence.Tag.IsEmpty)
				throw new FormatException("Expected 'tags' to be a YAML list of text values.");

			var tags = new List<string>();
			while (!parser.TryConsume<SequenceEnd>(out _))
			{
				if (!parser.TryConsume<Scalar>(out var tag) || !tag.Tag.IsEmpty ||
				    (tag.Style == ScalarStyle.Plain &&
				     (tag.Value.Length == 0 || tag.Value == "~" || string.Equals(tag.Value, "null", StringComparison.OrdinalIgnoreCase))))
					throw new FormatException("Expected a text value in the 'tags' list.");
				tags.Add(tag.Value);
			}
			return tags;
		}
	}
}
