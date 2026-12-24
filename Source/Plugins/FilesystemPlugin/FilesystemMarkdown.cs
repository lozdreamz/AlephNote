using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace AlephNote.Plugins.Filesystem
{
	internal sealed class FilesystemMarkdown
	{
		private static readonly Encoding Utf8 = new UTF8Encoding(NoteFormat.WriteBom, NoteFormat.RejectInvalidBytes);
		private static readonly Regex CreatedPattern = new Regex(NoteFormat.CreatedPattern, RegexOptions.CultureInvariant);
		private static readonly Regex TypedKey = new Regex(
			@"^(?:[-+]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][-+]?[0-9]+)?|0[xX][0-9a-fA-F]+|0[oO][0-7]+|[-+]?\.(?:inf|nan))$",
			RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

		public string Title { get; private set; }
		public string Body { get; private set; }
		public DateTimeOffset? Created { get; private set; }
		public IReadOnlyList<string> Tags { get; private set; } = Array.Empty<string>();
		public bool Pinned { get; private set; } = NoteFormat.DefaultPinned;
		public string ExtensionMetadata { get; private set; } = string.Empty;

		public static byte[] Write(FilesystemNote note, FilesystemNote previous)
		{
			var metadata = previous ?? note;
			var fields = new List<ParsingEvent> { new Scalar(NoteFormat.Title), QuotedScalar(note.Title) };
			if (note.Tags.Count > 0)
			{
				fields.Add(new Scalar(NoteFormat.Tags));
				fields.Add(new SequenceStart(AnchorName.Empty, TagName.Empty, true, SequenceStyle.Block));
				foreach (var tag in note.Tags) fields.Add(QuotedScalar(tag));
				fields.Add(new SequenceEnd());
			}
			if (metadata.OriginalCreationDate is DateTimeOffset created)
			{
				fields.Add(new Scalar(NoteFormat.Created));
				fields.Add(QuotedScalar(created.ToString(NoteFormat.CreatedFormat, CultureInfo.InvariantCulture)));
			}
			if (note.IsPinned != NoteFormat.DefaultPinned)
			{
				fields.Add(new Scalar(NoteFormat.Pinned));
				fields.Add(new Scalar(note.IsPinned ? "true" : "false"));
			}
			if (metadata.ExtensionMetadata.Length > 0)
				fields.AddRange(ReadExtensionMapping(metadata.ExtensionMetadata));

			var delimiterLine = NoteFormat.Delimiter + NoteFormat.NewLine;
			var header = EmitMapping(fields);
			var encoded = Utf8.GetBytes(delimiterLine + header + delimiterLine + note.Text);
			var preamble = Utf8.GetPreamble();
			if (preamble.Length == 0) return encoded;

			var result = new byte[preamble.Length + encoded.Length];
			Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
			Buffer.BlockCopy(encoded, 0, result, preamble.Length, encoded.Length);
			return result;
		}

		public static FilesystemMarkdown Read(byte[] bytes, string path)
		{
			try
			{
				var offset = NoteFormat.ReadBom && bytes.Length >= 3 &&
				             bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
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
						var note = new FilesystemMarkdown();
						note.ReadHeader(markdown.Substring(headerStart, start - headerStart));
						note.Body = end == markdown.Length ? string.Empty : markdown.Substring(end + 1);
						return note;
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
			return text.Substring(start, end - start).TrimEnd(' ', '\t', '\r') == NoteFormat.Delimiter;
		}

		private void ReadHeader(string header)
		{
			var parser = new Parser(new StringReader(header));
			ReadMappingStart(parser);
			var keys = new HashSet<string>(StringComparer.Ordinal);
			var extensions = new List<ParsingEvent>();
			while (!parser.TryConsume<MappingEnd>(out _))
			{
				var key = ReadKey(parser, keys);
				switch (key.Value)
				{
					case NoteFormat.Title:
						Title = ReadText(parser, NoteFormat.Title);
						break;
					case NoteFormat.Created:
						Created = ReadCreated(parser);
						break;
					case NoteFormat.Tags:
						Tags = ReadTags(parser);
						break;
					case NoteFormat.Pinned:
						Pinned = ReadPinned(parser);
						break;
					default:
						extensions.Add(key);
						ReadExtensionNode(parser, extensions, 0);
						break;
				}
			}
			parser.Consume<DocumentEnd>();
			parser.Consume<StreamEnd>();
			if (Title == null)
				throw new FormatException($"Expected a '{NoteFormat.Title}' field with a text value.");

			if (extensions.Count > 0)
			{
				var emitted = EmitMapping(extensions);
				var retained = ReadExtensionMapping(emitted);
				if (!SameEvents(extensions, retained))
					throw new FormatException("Unknown front matter metadata cannot be preserved losslessly.");
				ExtensionMetadata = emitted;
			}
		}

		private static void ReadMappingStart(IParser parser)
		{
			parser.Consume<StreamStart>();
			var document = parser.Consume<DocumentStart>();
			if (!document.IsImplicit)
				throw new FormatException("YAML document markers and directives are not supported inside front matter.");
			CheckNode(parser.Consume<MappingStart>());
		}

		private static Scalar ReadKey(IParser parser, HashSet<string> keys)
		{
			var key = parser.Consume<Scalar>();
			CheckNode(key);
			if (key.Style == ScalarStyle.Plain &&
			    (IsNull(key.Value) || IsBoolean(key.Value) || key.Value == "<<" || TypedKey.IsMatch(key.Value)))
				throw new FormatException("Expected a YAML string as a front matter key.");
			if (!keys.Add(key.Value))
				throw new FormatException($"Duplicate front matter key '{key.Value}'.");
			return key;
		}

		private static string ReadText(IParser parser, string field)
		{
			if (!parser.TryConsume<Scalar>(out var value) || (value.Style == ScalarStyle.Plain && IsNull(value.Value)))
				throw new FormatException($"Expected a text value in '{field}'.");
			CheckNode(value);
			return value.Value;
		}

		private static DateTimeOffset ReadCreated(IParser parser)
		{
			var text = ReadText(parser, NoteFormat.Created);
			if (!CreatedPattern.IsMatch(text) ||
			    !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var created))
				throw new FormatException($"Expected a UTC timestamp in '{NoteFormat.Created}'.");
			return created;
		}

		private static bool ReadPinned(IParser parser)
		{
			if (!parser.TryConsume<Scalar>(out var pinned) || pinned.Style != ScalarStyle.Plain || !IsBoolean(pinned.Value))
				throw new FormatException($"Expected a YAML boolean in '{NoteFormat.Pinned}'.");
			CheckNode(pinned);
			return bool.Parse(pinned.Value);
		}

		private static IReadOnlyList<string> ReadTags(IParser parser)
		{
			if (!parser.TryConsume<SequenceStart>(out var sequence))
				throw new FormatException($"Expected '{NoteFormat.Tags}' to be a YAML list of text values.");
			CheckNode(sequence);

			var tags = new List<string>();
			while (!parser.TryConsume<SequenceEnd>(out _))
				tags.Add(ReadText(parser, NoteFormat.Tags));
			return tags;
		}

		private static List<ParsingEvent> ReadExtensionMapping(string yaml)
		{
			var parser = new Parser(new StringReader(yaml));
			ReadMappingStart(parser);
			var keys = new HashSet<string>(StringComparer.Ordinal);
			var events = new List<ParsingEvent>();
			while (!parser.TryConsume<MappingEnd>(out _))
			{
				var key = ReadKey(parser, keys);
				switch (key.Value)
				{
					case NoteFormat.Title:
					case NoteFormat.Created:
					case NoteFormat.Tags:
					case NoteFormat.Pinned:
						throw new FormatException($"Reserved front matter key '{key.Value}' in extension metadata.");
				}
				events.Add(key);
				ReadExtensionNode(parser, events, 0);
			}
			parser.Consume<DocumentEnd>();
			parser.Consume<StreamEnd>();
			return events;
		}

		private static void ReadExtensionNode(IParser parser, List<ParsingEvent> events, int depth)
		{
			if (depth > 64)
				throw new FormatException("Front matter metadata exceeds the maximum nesting depth.");
			if (!parser.TryConsume<NodeEvent>(out var node))
				throw new FormatException("Expected a YAML value without an alias.");
			CheckNode(node);
			events.Add(node);

			if (node is SequenceStart)
			{
				while (!parser.TryConsume<SequenceEnd>(out _))
					ReadExtensionNode(parser, events, depth + 1);
				events.Add(new SequenceEnd());
			}
			else if (node is MappingStart)
			{
				var keys = new HashSet<string>(StringComparer.Ordinal);
				while (!parser.TryConsume<MappingEnd>(out _))
				{
					events.Add(ReadKey(parser, keys));
					ReadExtensionNode(parser, events, depth + 1);
				}
				events.Add(new MappingEnd());
			}
		}

		private static void CheckNode(NodeEvent node)
		{
			if (!node.Tag.IsEmpty || !node.Anchor.IsEmpty)
				throw new FormatException("Explicit YAML tags and anchors are not supported in front matter.");
		}

		private static bool IsNull(string value)
		{
			return value.Length == 0 || value == "~" || string.Equals(value, "null", StringComparison.OrdinalIgnoreCase);
		}

		private static bool IsBoolean(string value)
		{
			return value == "true" || value == "True" || value == "TRUE" ||
			       value == "false" || value == "False" || value == "FALSE";
		}

		private static bool SameEvents(IReadOnlyList<ParsingEvent> original, IReadOnlyList<ParsingEvent> retained)
		{
			if (original.Count != retained.Count) return false;
			for (var i = 0; i < original.Count; i++)
			{
				if (original[i].GetType() != retained[i].GetType()) return false;
				if (original[i] is Scalar a && retained[i] is Scalar b &&
				    (a.Value != b.Value || (a.Style == ScalarStyle.Plain) != (b.Style == ScalarStyle.Plain)))
					return false;
			}
			return true;
		}

		private static Scalar QuotedScalar(string value)
		{
			return new Scalar(AnchorName.Empty, TagName.Empty, value, ScalarStyle.DoubleQuoted, false, true);
		}

		private static string EmitMapping(IEnumerable<ParsingEvent> fields)
		{
			using (var writer = new StringWriter(CultureInfo.InvariantCulture))
			{
				var yaml = new Emitter(writer, EmitterSettings.Default.WithNewLine(NoteFormat.NewLine).WithIndentedSequences());
				yaml.Emit(new StreamStart());
				yaml.Emit(new DocumentStart());
				yaml.Emit(new MappingStart());
				foreach (var field in fields) yaml.Emit(field);
				yaml.Emit(new MappingEnd());
				yaml.Emit(new DocumentEnd(true));
				yaml.Emit(new StreamEnd());

				var result = writer.ToString();
				return result.EndsWith(NoteFormat.NewLine, StringComparison.Ordinal) ? result : result + NoteFormat.NewLine;
			}
		}
	}
}
