using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using AlephNote.Common.Network;
using AlephNote.Common.Plugins;
using AlephNote.Common.Repository;
using AlephNote.Common.Settings;
using AlephNote.Common.Settings.Types;
using AlephNote.Common.Shortcuts;
using AlephNote.Common.Util;
using AlephNote.Common.Util.Search;
using AlephNote.PluginInterface;
using AlephNote.PluginInterface.AppContext;
using AlephNote.PluginInterface.Objects;
using AlephNote.PluginInterface.Util;
using AlephNote.Plugins.Filesystem;

namespace AlephNote.Checks
{
	public static class FilesystemPluginChecks
	{
		private static readonly List<INote> NoNotes = new List<INote>();
		private const ConflictResolutionStrategy ClientWithConflict = ConflictResolutionStrategy.UseClientCreateConflictFile;
		private const string InterruptionCase = "CheckInterruptedProcess";
		private const string InterruptedNoteText = "original before process exit";
		private const int InterruptedExitCode = 37;

		public static int Run(string runner, string buildDirectory)
		{
			var runId = Guid.NewGuid();
			var root = Directory.CreateDirectory(RunDirectory(runId)).FullName;
			var context = new TestContext(root);
			context.FormatFixtures = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(runner), "..", "StorageFormat", "tests"));
			var cases = new Action<Fixture>[]
			{
				CheckLegacyUpdateSettings,
				CheckDestinationAppearsAfterScan,
				CheckMoveRollsBack,
				CheckFailedRollbackLeavesRecoveryFile,
				CheckInterruptedProcess,
				CheckChangedOrLockedFileCannotBeDeleted,
				CheckLockAndExternalEditConflict,
				CheckLocalEditDuringUpload,
				CheckLegacyNoteWithoutTags,
				CheckTagCreationAndRestore,
				CheckTagOnlyUploadAndRemoval,
				CheckExternalTagChanges,
				CheckTagsSurviveRenameAndMove,
				CheckTagConflict,
				CheckTagEditDuringUpload,
				CheckInvalidTagsKeepFile,
				CheckStorageFormatFixtures,
				CheckMalformedMetadataKeepsFiles,
				CheckCreationDateLifecycle,
				CheckLegacyUnknownCreationDate,
				CheckPinnedLifecycle,
				CheckExternalPinChanges,
				CheckMetadataConflictCopies,
				CheckManualPinnedConflict,
				CheckPinEditDuringUpload,
				CheckVersionedFileImport,
				CheckNoOpMetadataSync
			};

			var failed = 0;
			foreach (var test in cases)
			{
				try
				{
					var folder = NewFolder(root, test.Method.Name);
					if (test.Method.Name == InterruptionCase)
						RunInterruptedProcess(runner, buildDirectory, runId);
					test(new Fixture(context, folder));
					Console.WriteLine("PASS " + test.Method.Name);
				}
				catch (Exception error)
				{
					failed++;
					Console.WriteLine("FAIL " + test.Method.Name + ": " + error);
				}
			}

			Console.WriteLine("{0} passed, {1} failed.", cases.Length - failed, failed);
			if (failed != 0)
			{
				Console.WriteLine("Synthetic test files: " + root);
				return 1;
			}

			foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
				new FileInfo(file).IsReadOnly = false;
			Directory.Delete(root, true);
			return 0;
		}

		public static void InterruptAfterDetaching(Guid runId)
		{
			var root = RunDirectory(runId);
			var folder = Path.Combine(root, InterruptionCase);
			Check((File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0 &&
			      (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0 &&
			      !Directory.EnumerateFileSystemEntries(folder).Any(), "Expected the empty synthetic interruption folder.");
			var fixture = new Fixture(new TestContext(root), folder);
			var note = fixture.CreateSavedNote(InterruptedNoteText);

			// Exit the child without unwinding the rollback handler after the original has moved.
			Action interrupt = () => Environment.Exit(InterruptedExitCode);
			Invoke(RemoveOriginalMethod(), null, note, interrupt);
		}

		private static void RunInterruptedProcess(string runner, string buildDirectory, Guid runId)
		{
			var arguments = string.Format("-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{0}\" -BuildDirectory \"{1}\" -InterruptedRunId {2:N}",
				runner, Path.Combine(buildDirectory, "."), runId);
			var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, arguments) { UseShellExecute = false };
			using (var child = Process.Start(start))
			{
				if (!child.WaitForExit(15000))
				{
					child.Kill();
					throw new TimeoutException("The synthetic interruption process did not exit.");
				}
				Check(child.ExitCode == InterruptedExitCode, "The child did not reach the interruption point. Exit code: " + child.ExitCode);
			}
		}

		private static void CheckInterruptedProcess(Fixture test)
		{
			Check(Directory.GetFiles(test.Folder, "*.md").Length == 0, "The interrupted operation unexpectedly published a note.");
			var backup = Directory.GetFiles(test.Folder, ".alephnote-*.bak").Single();
			Check(File.ReadAllText(backup).EndsWith(InterruptedNoteText, StringComparison.Ordinal), "The recovery file lost the original note.");
			var error = ExpectIoError(() => test.Scan(NoNotes));
			Check(error.Message.Contains(backup), "Sync accepted the interrupted operation instead of identifying its recovery file.");
		}

		private static void CheckLegacyUpdateSettings(Fixture test)
		{
			var original = test.Context.Settings;
			var xml = XElement.Parse(original.Serialize());
			xml.Add(new XElement("CheckForUpdates", true), new XElement("UpdateToPrerelease", true));
			var shortcuts = xml.Element("Shortcuts");
			shortcuts.Add(new XElement("Value", new XAttribute("Key", "CheckForUpdates"), "Control + F12 [Global]"));

			var path = Path.Combine(test.Folder, "legacy-settings.xml");
			xml.Save(path);
			var loaded = AppSettings.Load(path);

			Check(loaded.ActiveAccount.ID == original.ActiveAccount.ID, "Loading legacy settings changed the active account.");
			Check(loaded.Shortcuts.Count() == original.Shortcuts.Count() &&
			      loaded.Shortcuts.All(s => original.Shortcuts.Contains(s.Key) &&
			                                original.Shortcuts.ListData[s.Key].Serialize() == s.Value.Serialize()),
			      "Loading legacy settings changed the other shortcuts.");
			Check(!ShortcutManager.Contains("CheckForUpdates"), "The old update command is still registered.");

			loaded.Save();
			var saved = XElement.Load(path);
			Check(saved.Element("CheckForUpdates") == null && saved.Element("UpdateToPrerelease") == null,
			      "Saving settings wrote the retired update flags.");
			Check(!saved.Element("Shortcuts").Elements("Value").Any(v => (string)v.Attribute("Key") == "CheckForUpdates"),
			      "The old update shortcut survived saving.");
		}

		private static void CheckDestinationAppearsAfterScan(Fixture test)
		{
			var note = test.NewNote("local");
			var path = test.NotePath(note);
			test.Scan(new List<INote> { note });
			File.WriteAllText(path, Document("external"));

			var error = ExpectIoError(() => test.Upload(note));
			Check(error.Message.Contains(path), "The upload error should identify the occupied path.");
			Check(File.ReadAllText(path) == Document("external"), "The external file was overwritten.");
			Check(note.Text == "local", "The local text was changed by the failed upload.");
		}

		private static void CheckMoveRollsBack(Fixture test)
		{
			CheckInterruptedMove(test, false);
		}

		private static void CheckFailedRollbackLeavesRecoveryFile(Fixture test)
		{
			CheckInterruptedMove(test, true);
		}

		private static void CheckInterruptedMove(Fixture test, bool occupyOriginal)
		{
			var note = test.CreateSavedNote("original");
			var source = test.NotePath(note);
			var original = File.ReadAllText(source);
			var destination = Path.Combine(NewFolder(test.Folder, "target"), Path.GetFileName(source));
			var staged = Path.Combine(test.Folder, "staged.tmp");
			File.WriteAllText(staged, Document("staged"));
			var callbackRan = false;

			// Inject the external writes after the real code has moved the original aside.
			Action publish = () =>
			{
				callbackRan = true;
				File.WriteAllText(destination, Document("external destination"));
				if (occupyOriginal) File.WriteAllText(source, Document("external source"));
				File.Move(staged, destination);
			};
			var error = ExpectIoError(() => Invoke(RemoveOriginalMethod(), null, note, publish));

			Check(callbackRan, "The test did not reach the publication step.");
			Check(File.ReadAllText(staged) == Document("staged"), "The unpublished content was lost.");
			Check(File.ReadAllText(destination) == Document("external destination"), "The destination was overwritten.");
			var backups = Directory.GetFiles(test.Folder, ".alephnote-*.bak");
			if (!occupyOriginal)
			{
				Check(File.ReadAllText(source) == original, "The original was not restored.");
				Check(backups.Length == 0, "A backup was left after successful rollback.");
				return;
			}

			Check(File.ReadAllText(source) == Document("external source"), "The file blocking rollback was overwritten.");
			Check(backups.Length == 1 && File.ReadAllText(backups[0]) == original, "The original was not kept for recovery.");
			Check(error.Message.Contains(backups[0]), "The error should identify the recovery file.");
			var scanError = ExpectIoError(() => test.Scan(NoNotes));
			Check(scanError.Message.Contains(backups[0]), "The next scan did not report the recovery file.");
		}

		private static void CheckChangedOrLockedFileCannotBeDeleted(Fixture test)
		{
			var note = test.CreateSavedNote("original");
			var path = test.NotePath(note);
			var original = File.ReadAllText(path);
			test.Scan(NoNotes, new List<INote> { note });

			using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
				ExpectIoError(() => test.Connection.DeleteNote(note));

			Check(File.ReadAllText(path) == original, "The locked file was changed.");
			File.Delete(path);
			File.WriteAllText(path, Document("replacement"));
			var error = ExpectIoError(() => test.Connection.DeleteNote(note));
			Check(error.Message.Contains(path), "The delete error should identify the replaced file.");
			Check(File.ReadAllText(path) == Document("replacement"), "Deletion removed the replacement.");
			Check(test.Connection.ListMissingNotes(NoNotes).Count == 0, "A pending deletion was reimported.");
		}

		private static void CheckLockAndExternalEditConflict(Fixture test)
		{
			var note = test.CreateSavedNote("original");
			var path = test.NotePath(note);
			note.IsLocked = true;
			test.Scan(new List<INote> { note });
			test.Upload(note);
			Check(new FileInfo(path).IsReadOnly, "Locking did not set the read-only attribute.");

			note.IsLocked = false;
			test.Scan(new List<INote> { note });
			test.Upload(note);
			Check(!new FileInfo(path).IsReadOnly, "Unlocking did not clear the read-only attribute.");

			note.Text = "local revision";
			File.WriteAllText(path, Document("external revision"));
			test.Scan(new List<INote> { note });
			INote conflict;
			bool keepDirty;
			var result = test.Connection.UploadNoteToRemote(ref note, out conflict, out keepDirty, ClientWithConflict);

			Check(result == RemoteUploadResult.Conflict, "The external edit did not produce a conflict.");
			Check(conflict != null && conflict.Text == "external revision", "The external text is missing from the conflict note.");
			Check(File.ReadAllText(path).EndsWith("local revision", StringComparison.Ordinal), "The chosen local revision was not published.");
		}

		private static void CheckLocalEditDuringUpload(Fixture test)
		{
			var context = test.Context;
			var repository = test.OpenRepository();
			var note = test.NewNote("first revision");
			repository.Notes.Add(note);
			repository.SaveNote(note);
			var path = test.NotePath(note);
			var editedDuringUpload = false;
			context.BeforeInvoke = () =>
			{
				if (!File.Exists(path)) return;
				context.BeforeInvoke = null;
				note.Text = "newer revision";
				repository.SaveNote(note);
				editedDuringUpload = true;
			};

			try
			{
				test.Sync(repository);
			}
			finally
			{
				context.BeforeInvoke = null;
			}
			Check(editedDuringUpload, "The edit was not injected between upload and acknowledgement.");
			Check(note.Text == "newer revision" && !note.IsRemoteSaved, "Acknowledgement discarded the newer local edit.");
			Check(File.ReadAllText(path).EndsWith("first revision", StringComparison.Ordinal), "The first upload did not publish its snapshot.");

			test.Sync(repository);
			Check(note.IsRemoteSaved && File.ReadAllText(path).EndsWith("newer revision", StringComparison.Ordinal), "The next sync did not upload the newer edit.");
			Check(Directory.GetFiles(test.Folder, "*.md").Length == 1, "The edit created another Markdown file.");
		}

		private static void CheckLegacyNoteWithoutTags(Fixture test)
		{
			var repository = test.OpenRepository();
			var id = Guid.NewGuid();
			var path = Path.Combine(test.Folder, id.ToString("N") + ".md");
			var document = Document("old body\n---\nwith a delimiter");
			File.WriteAllText(path, document);

			test.Sync(repository);
			var note = repository.Notes.Single();
			Check(note.UniqueName == id.ToString("B") && note.Title == "Test" && note.Text == "old body\n---\nwith a delimiter",
			      "The old Markdown note did not load correctly.");
			Check(note.Tags.Count == 0 && File.ReadAllText(path) == document, "Reading old Markdown changed the file or added tags.");

			var cachePath = Directory.GetFiles(Path.Combine(test.Folder, "cache"), "*.xml", SearchOption.AllDirectories)
				.Single(p => Path.GetFileNameWithoutExtension(p) == note.UniqueName);
			var xml = XElement.Load(cachePath);
			xml.Element("data").Element("fsnote").Element("Tags").Remove();
			xml.Save(cachePath);

			var reopened = test.OpenRepository();
			LoadNotesFromLocal(reopened);
			Check(reopened.Notes.Single().Tags.Count == 0, "A cache entry without a Tags element did not load.");
			test.Sync(reopened);
			Check(File.ReadAllText(path) == document, "Opening the old cache caused a Markdown rewrite.");
		}

		private static void CheckTagCreationAndRestore(Fixture test)
		{
			var repository = test.OpenRepository();
			Check(repository.SupportsTags, "The Filesystem repository does not advertise tag support.");
			var note = repository.CreateNewNote();
			note.Title = "Test";
			note.Text = "\nSynthetic body\n---\n";
			var tags = new[] { "\u043b\u0438\u043d\u0443\u043a\u0441", "yaml: \"quotes\" # [brackets] \\", "null", "line\r\nbreak\tend" };
			foreach (var tag in tags) note.Tags.Add(tag);

			test.Sync(repository);
			var path = test.NotePath(note);
			var document = File.ReadAllText(path);
			Check(document.StartsWith("---\ntitle: \"Test\"\ntags:\n", StringComparison.Ordinal), "Tags are missing from the YAML front matter.");
			Check(note.IsRemoteSaved, "The new note was not marked as synchronized.");

			var reopened = test.OpenRepository();
			LoadNotesFromLocal(reopened);
			var cached = reopened.Notes.Single();
			Check(cached.UniqueName == note.UniqueName && cached.IsRemoteSaved && cached.Tags.SequenceEqual(tags),
			      "The local cache did not retain the tags.");

			var clean = test.OpenRepository("clean-cache");
			test.Sync(clean);
			var restored = clean.Notes.Single();
			Check(restored.UniqueName == note.UniqueName && restored.Title == note.Title && restored.Text == note.Text &&
			      restored.Tags.SequenceEqual(tags), "Markdown did not restore the full note and tags into a clean cache.");
			Check(clean.EnumerateAllTags().Contains(tags[0]) && SearchStringParser.Parse(SearchStringParser.GetTagSearch(tags[1])).IsMatch(restored),
			      "The restored tags did not reach the existing tag index or filter.");
			Check(File.ReadAllText(path) == document, "Restoring from Markdown rewrote the note.");
		}

		private static void CheckTagOnlyUploadAndRemoval(Fixture test)
		{
			var repository = test.OpenRepository();
			var note = repository.CreateNewNote();
			note.Title = "Test";
			note.Text = "unchanged body";
			test.Sync(repository);
			var path = test.NotePath(note);

			note.Tags.Add("alpha");
			note.Tags.Add("beta");
			Check(!note.IsLocalSaved && !note.IsRemoteSaved, "Changing tags did not mark the note dirty.");
			test.Sync(repository);
			Check(note.IsRemoteSaved && test.ReadNote(path).Tags.SequenceEqual(new[] { "alpha", "beta" }),
			      "A tag-only edit was not uploaded.");

			note.Tags.Move(1, 0);
			test.Sync(repository);
			Check(test.ReadNote(path).Tags.SequenceEqual(new[] { "beta", "alpha" }), "The new tag order was not uploaded.");

			note.Tags.Clear();
			test.Sync(repository);
			var restored = test.ReadNote(path);
			Check(note.IsRemoteSaved && restored.Tags.Count == 0 && restored.Title == note.Title && restored.Text == note.Text,
			      "Removing all tags did not preserve the rest of the note.");
			Check(!File.ReadAllText(path).Contains("\ntags:") && restored.CreationDate == note.CreationDate,
			      "Removing tags did not omit the empty list or retain the creation date.");
		}

		private static void CheckExternalTagChanges(Fixture test)
		{
			var repository = test.OpenRepository();
			var note = repository.CreateNewNote();
			note.Title = "Test";
			note.Text = "unchanged body";
			note.Tags.Add("before");
			test.Sync(repository);
			var path = test.NotePath(note);
			var document = "---\r\ntags: [externally-added, 'new: #tag']\r\ntitle: Test\r\n---\r\n" + note.Text;
			File.WriteAllText(path, document);

			test.Sync(repository);
			Check(note.IsLocalSaved && note.IsRemoteSaved && note.Tags.SequenceEqual(new[] { "externally-added", "new: #tag" }),
			      "The tag-only disk edit was not applied to the open note.");
			Check(note.Text == "unchanged body" && File.ReadAllText(path) == document, "Downloading tags changed the body or rewrote Markdown.");

			File.WriteAllText(path, Document(note.Text, "[]"));
			test.Sync(repository);
			Check(note.Tags.Count == 0, "An explicit empty YAML list did not clear the local tags.");
		}

		private static void CheckTagsSurviveRenameAndMove(Fixture test)
		{
			var repository = test.OpenRepository();
			var note = repository.CreateNewNote();
			note.Title = "Test";
			note.Text = "body";
			note.Tags.Add("keep");
			test.Sync(repository);
			var original = test.NotePath(note);

			note.Title = "Renamed";
			note.Text = "edited body";
			test.Sync(repository);
			var renamed = test.ReadNote(original);
			Check(renamed.Title == note.Title && renamed.Text == note.Text && renamed.Tags.SequenceEqual(new[] { "keep" }),
			      "Editing the title or text lost the tags or changed the file name.");

			note.Path = DirectoryPath.Create("folder");
			test.Sync(repository);
			var moved = Path.Combine(test.Folder, "folder", Path.GetFileName(original));
			Check(!File.Exists(original) && test.ReadNote(moved).Tags.SequenceEqual(new[] { "keep" }),
			      "Moving the note changed its GUID file name or lost its tags.");
		}

		private static void CheckTagConflict(Fixture test)
		{
			var repository = test.OpenRepository();
			var note = repository.CreateNewNote();
			note.Title = "Test";
			note.Text = "identical body";
			note.Tags.Add("base");
			test.Sync(repository);
			var path = test.NotePath(note);
			note.Tags[0] = "local";
			File.WriteAllText(path, Document(note.Text, "[external]"));

			test.Sync(repository);
			Check(note.IsRemoteSaved && test.ReadNote(path).Tags.SequenceEqual(new[] { "local" }),
			      "The chosen local tags were not published.");
			var reopened = test.OpenRepository();
			LoadNotesFromLocal(reopened);
			var conflict = reopened.Notes.Single(n => n.IsConflictNote);
			Check(conflict.UniqueName != note.UniqueName && conflict.Text == note.Text &&
			      conflict.Tags.SequenceEqual(new[] { "external" }), "The conflict copy did not preserve the external tags.");
		}

		private static void CheckTagEditDuringUpload(Fixture test)
		{
			var repository = test.OpenRepository();
			var note = repository.CreateNewNote();
			note.Title = "Test";
			note.Text = "unchanged body";
			test.Sync(repository);
			var path = test.NotePath(note);
			var previousDocument = File.ReadAllText(path);
			note.Tags.Add("upload snapshot");
			var context = test.Context;
			var editedDuringUpload = false;
			context.BeforeInvoke = () =>
			{
				if (File.ReadAllText(path) == previousDocument) return;
				context.BeforeInvoke = null;
				note.Tags[0] = "newer local tag";
				repository.SaveNote(note);
				editedDuringUpload = true;
			};

			try
			{
				test.Sync(repository);
			}
			finally
			{
				context.BeforeInvoke = null;
			}
			Check(editedDuringUpload && note.IsLocalSaved && !note.IsRemoteSaved &&
			      note.Tags.SequenceEqual(new[] { "newer local tag" }), "Acknowledging the upload discarded the newer tag edit.");
			Check(test.ReadNote(path).Tags.SequenceEqual(new[] { "upload snapshot" }), "The first upload did not publish its tag snapshot.");

			test.Sync(repository);
			Check(note.IsRemoteSaved && test.ReadNote(path).Tags.SequenceEqual(new[] { "newer local tag" }),
			      "The next synchronization did not upload the newer tags to the same file.");
		}

		private static void CheckInvalidTagsKeepFile(Fixture test)
		{
			var note = test.CreateSavedNote("original");
			var path = test.NotePath(note);
			var dirty = note.Clone();
			dirty.Tags.Add("local");
			var headers = new[]
			{
				"tags: scalar", "tags: null", "tags: [nested: value]", "tags: [~]",
				"tags:\n  -", "tags: []\ntags: [duplicate]", "tags: [broken"
			};
			foreach (var header in headers)
			{
				var document = "---\ntitle: Test\n" + header + "\n---\noriginal";
				File.WriteAllText(path, document);
				test.Scan(new List<INote> { note });
				var downloadError = ExpectIoError(() => test.Connection.NeedsDownload(note));
				var uploadError = ExpectIoError(() => test.Upload(dirty));
				Check(downloadError.Message.Contains(path) && uploadError.Message.Contains(path),
				      "The error should identify the note with malformed tags.");
				Check(File.ReadAllText(path) == document && !dirty.IsRemoteSaved && dirty.Tags.SequenceEqual(new[] { "local" }),
				      "Handling malformed tags changed the file or discarded the local edit.");
			}
		}

		private static void CheckStorageFormatFixtures(Fixture test)
		{
			var full = CopyFormatFixture(test, 1);
			var note = test.ReadNote(full);
			var created = new DateTimeOffset(2026, 12, 24, 8, 30, 0, TimeSpan.Zero).AddTicks(1234567);
			var body = "# \u0417\u0430\u0433\u043e\u043b\u043e\u0432\u043e\u043a \u0432 \u0442\u0435\u043b\u0435\n\n---\n" +
			           "\u041d\u043e\u0432\u0430\u044f \u0441\u0442\u0440\u043e\u043a\u0430 \u043f\u043e\u0441\u043b\u0435 \u0440\u0430\u0437\u0434\u0435\u043b\u0438\u0442\u0435\u043b\u044f.\n";
			Check(note.Title == "\u0418\u0434\u0435\u0438 \u0434\u043b\u044f \u0421\u0435\u0440\u0432\u0430\u0447\u043a\u0430" &&
			      note.Text == body && note.CreationDate == created && note.CreationDate.Offset == TimeSpan.Zero &&
			      note.IsPinned && note.Tags.SequenceEqual(new[] { "server", "\u0438\u0434\u0435\u0438", "null" }),
			      "The full note did not restore its ordered metadata and body.");
			var empty = test.ReadNote(CopyFormatFixture(test, 2));
			Check(empty.Title == "" && empty.Text == "" && empty.Tags.Count == 0 && !empty.IsPinned &&
			      empty.CreationDate == DateTimeOffset.MinValue, "An empty note or an absent creation date was interpreted incorrectly.");
			var legacy = test.ReadNote(CopyFormatFixture(test, 3));
			var tagged = test.ReadNote(CopyFormatFixture(test, 4));
			Check(legacy.Title == "Legacy" && legacy.Tags.Count == 0 && !legacy.IsPinned && tagged.Tags.SequenceEqual(new[] { "second", "first" }),
			      "The legacy notes did not retain their data.");

			var unicodeBom = new UTF8Encoding(true, true);
			var source = File.ReadAllText(full).Replace("\n", "\r\n");
			File.WriteAllText(full, source, unicodeBom);
			var original = File.ReadAllBytes(full);
			note = test.ReadNote(full);
			Check(File.ReadAllBytes(full).SequenceEqual(original) && note.Text == body.Replace("\n", "\r\n"),
			      "Reading BOM and CRLF changed the file or its body.");
			note.Title += "!";
			test.Upload(note);
			var rewritten = File.ReadAllBytes(full);
			var header = File.ReadAllText(full);
			Check(rewritten[0] == '-' && header.Contains("\ncreated: \"2026-12-24T08:30:00.1234567Z\"\n") &&
			      header.Contains("\npinned: true\n") && header.EndsWith(note.Text, StringComparison.Ordinal),
			      "Writing did not use LF front matter, UTF-8 without BOM and the untouched CRLF body.");
			var restored = test.ReadNote(full);
			Check(restored.CreationDate == created && restored.IsPinned && restored.Tags.SequenceEqual(note.Tags),
			      "The rewritten note did not retain the metadata.");

			var extension = CopyFormatFixture(test, 5);
			var withExtension = test.ReadNote(extension);
			var metadata = ExtensionMetadata(withExtension);
			Check(metadata.Contains("enabled: true") && metadata.Contains("literal: \"true\"") &&
			      metadata.Contains("count: 42") && metadata.Contains("missing: null") && metadata.Contains("nested:"),
			      "Extension metadata lost scalar types or structure.");
			withExtension.Title += "!";
			test.Upload(withExtension);
			Check(ExtensionMetadata(test.ReadNote(extension)) == metadata, "Writing lost unknown YAML metadata.");
		}

		private static void CheckMalformedMetadataKeepsFiles(Fixture test)
		{
			var note = test.CreateSavedNote("original");
			var path = test.NotePath(note);
			var dirty = note.Clone();
			dirty.IsPinned = true;
			var invalid = Directory.GetFiles(Path.Combine(test.Context.FormatFixtures, "invalid"), "*.md")
				.Select(File.ReadAllBytes).ToList();
			Check(invalid.Count == 9, "The invalid Markdown fixtures are missing.");
			invalid.Add(new byte[] { 0xFF, 0xFE });
			invalid.Add(Encoding.UTF8.GetBytes(Document("original").Replace("title: \"Test\"", "title: [test]")));
			invalid.Add(Encoding.UTF8.GetBytes(Document("original").Replace("title: \"Test\"", "title: Test\ncreated: 2026-02-31T12:00:00Z")));
			foreach (var bytes in invalid)
			{
				File.WriteAllBytes(path, bytes);
				test.Scan(new List<INote> { note });
				Check(ExpectIoError(() => test.Connection.NeedsDownload(note)).Message.Contains(path), "Read error did not name the file.");
				Check(ExpectIoError(() => test.Upload(dirty)).Message.Contains(path), "Upload error did not name the file.");
				Check(ExpectIoError(() => test.Connection.DeleteNote(note)).Message.Contains(path), "Delete error did not name the file.");
				Check(File.ReadAllBytes(path).SequenceEqual(bytes) && !dirty.IsRemoteSaved && dirty.IsPinned,
				      "An operation changed a malformed file or discarded the local edit.");
			}
		}

		private static void CheckCreationDateLifecycle(Fixture test)
		{
			var repository = test.OpenRepository();
			var now = DateTimeOffset.UtcNow;
			var note = repository.CreateNewNote();
			var created = note.CreationDate;
			Check(created >= now && created <= DateTimeOffset.UtcNow && created.Offset == TimeSpan.Zero,
			      "A new note did not receive a UTC creation date.");
			test.Sync(repository);
			var path = test.NotePath(note);
			File.SetCreationTimeUtc(path, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));

			note.Title = "Renamed";
			note.Text = "Edited";
			note.Tags.Add("keep");
			note.IsPinned = true;
			test.Sync(repository);
			Check(test.ReadNote(path).CreationDate == created, "Editing changed the creation date.");

			note.Path = note.Path.SubDir("moved");
			test.Sync(repository);
			var moved = Path.Combine(test.Folder, "moved", Path.GetFileName(path));
			Check(!File.Exists(path) && test.ReadNote(moved).CreationDate == created, "Moving changed the creation date or UUID.");

			var cached = test.OpenRepository();
			LoadNotesFromLocal(cached);
			var fresh = test.OpenRepository("new-profile");
			test.Sync(fresh);
			Check(cached.Notes.Single().CreationDate == created && fresh.Notes.Single().CreationDate == created,
			      "The date was not restored from the cache and from the Markdown file.");
		}

		private static void CheckLegacyUnknownCreationDate(Fixture test)
		{
			var path = CopyFormatFixture(test, 3);
			var original = File.ReadAllBytes(path);
			File.SetCreationTimeUtc(path, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
			var repository = test.OpenRepository();
			test.Sync(repository);
			var note = repository.Notes.Single();
			Check(note.CreationDate == DateTimeOffset.MinValue && note.DateTooltip.Contains("Created: Unknown") &&
			      File.ReadAllBytes(path).SequenceEqual(original), "Opening legacy Markdown invented a date or wrote to disk.");

			var cachePath = Directory.GetFiles(Path.Combine(test.Folder, "cache"), "*.xml", SearchOption.AllDirectories)
				.Single(p => Path.GetFileNameWithoutExtension(p) == note.UniqueName);
			var xml = XElement.Load(cachePath);
			var data = xml.Element("data").Element("fsnote");
			data.Element("CreationDateKnown").Remove();
			data.Element("IsPinned").Remove();
			data.Element("ExtensionMetadata").Remove();
			data.Element("CreationDate").Value = "2001-01-01T00:00:00.0000000+00:00";
			xml.Save(cachePath);
			var reopened = test.OpenRepository();
			LoadNotesFromLocal(reopened);
			var cached = reopened.Notes.Single();
			Check(cached.CreationDate == DateTimeOffset.MinValue && !cached.IsPinned, "Legacy XML defaults were not applied.");
			test.Sync(reopened);
			Check(File.ReadAllBytes(path).SequenceEqual(original), "Opening a legacy cache rewrote the note.");
			cached.Title = "Edited legacy";
			test.Sync(reopened);
			Check(!File.ReadAllText(path).Contains("\ncreated:") && test.ReadNote(path).CreationDate == DateTimeOffset.MinValue,
			      "Updating a legacy note published an invented creation date.");
		}

		private static void CheckPinnedLifecycle(Fixture test)
		{
			var repository = test.OpenRepository();
			Check(repository.SupportsPinning, "The plugin did not enable the existing pin command.");
			var note = repository.CreateNewNote();
			note.Title = "Z";
			var other = repository.CreateNewNote();
			other.Title = "A";
			test.Sync(repository);

			note.IsPinned = true;
			Check(!note.IsRemoteSaved && note.Clone().IsPinned, "A pin-only change did not mark the note for upload or survive cloning.");
			var comparer = AppSettings.COMPARER_PIN_NAME_CI_RAW;
			Check(comparer.Compare(note, other) < 0, "The existing pinned sort did not put the note first.");
			test.Sync(repository);
			var path = test.NotePath(note);
			Check(note.IsRemoteSaved && test.ReadNote(path).IsPinned, "A pin-only change was not published.");
			var cached = test.OpenRepository();
			LoadNotesFromLocal(cached);
			var fresh = test.OpenRepository("new-profile");
			test.Sync(fresh);
			Check(cached.Notes.Single(n => n.EqualID(note)).IsPinned && fresh.Notes.Single(n => n.EqualID(note)).IsPinned,
			      "Pinning did not survive restoring the cache and opening a new profile.");

			var cachedNote = cached.Notes.Single(n => n.EqualID(note));
			cachedNote.IsPinned = false;
			test.Sync(cached);
			Check(cachedNote.IsRemoteSaved && !test.ReadNote(path).IsPinned && !File.ReadAllText(path).Contains("\npinned:"),
			      "Unpinning did not remove the persisted pin.");
		}

		private static void CheckExternalPinChanges(Fixture test)
		{
			var repository = test.OpenRepository();
			var legacy = CopyFormatFixture(test, 4);
			var oldDocument = File.ReadAllText(legacy);
			test.Sync(repository);
			var note = repository.Notes.Single();
			var time = File.GetLastWriteTimeUtc(legacy);
			var external = oldDocument.Replace("title: Legacy with tags\n", "title: Legacy with tags\npinned: true\n");
			File.WriteAllText(legacy, external);
			File.SetLastWriteTimeUtc(legacy, time);
			var notifications = test.Context.PinNotifications;
			test.Sync(repository);
			Check(test.Context.PinNotifications == notifications + 1, "The existing UI feedback did not receive the remote pin change.");
			Check(note.IsPinned && note.IsRemoteSaved && note.CreationDate == DateTimeOffset.MinValue &&
			      note.Tags.SequenceEqual(new[] { "second", "first" }) && File.ReadAllText(legacy) == external,
			      "An external pin-only change with unchanged mtime was ignored or rewrote the file.");

			File.WriteAllText(legacy, oldDocument);
			File.SetLastWriteTimeUtc(legacy, time);
			test.Sync(repository);
			Check(!note.IsPinned && note.IsRemoteSaved, "An external unpin did not reach the existing note.");
		}

		private static void CheckMetadataConflictCopies(Fixture test)
		{
			var path = CopyFormatFixture(test, 5);
			var original = File.ReadAllText(path).Replace("title: Extensions\n", "title: Extensions\ntags: [second, first, second]\n");
			File.WriteAllText(path, original);
			var tags = new[] { "second", "first", "second" };
			var repository = test.OpenRepository();
			test.Sync(repository);
			var note = repository.Notes.Single();
			var created = note.CreationDate;
			note.IsPinned = true;
			File.WriteAllText(path, original.Replace("count: 42", "count: 43").Replace("Extension body.", "External body."));
			test.Sync(repository);
			var actual = test.ReadNote(path);
			var firstConflict = repository.Notes.Single(n => n.IsConflictNote);
			Check(actual.IsPinned && actual.Text == note.Text && actual.CreationDate == created &&
			      ExtensionMetadata(actual).Contains("count: 43") && !firstConflict.IsPinned &&
			      firstConflict.Text.Contains("External body.") && firstConflict.CreationDate == created &&
			      ExtensionMetadata(firstConflict).Contains("count: 43") && firstConflict.Tags.SequenceEqual(tags), "Client conflict resolution lost disk metadata or the remote version.");

			var settings = test.Context.Settings;
			var strategy = settings.ConflictResolution;
			settings.ConflictResolution = ConflictResolutionStrategyConfig.UseServerCreateConflictFile;
			try
			{
				note.Text = "local text";
				var remote = File.ReadAllText(path).Replace("count: 43", "count: 44").Replace("pinned: true\n", "");
				File.WriteAllText(path, remote);
				test.Sync(repository);
				var reopened = test.OpenRepository();
				LoadNotesFromLocal(reopened);
				var copy = reopened.Notes.Single(n => n.IsConflictNote && n.Text == "local text");
				Check(!note.IsPinned && note.CreationDate == created && ExtensionMetadata(note).Contains("count: 44") &&
				      copy.IsPinned && copy.CreationDate == created && ExtensionMetadata(copy).Contains("count: 43") && copy.Tags.SequenceEqual(tags),
				      "Server conflict resolution or XML cache lost the metadata of one version.");
			}
			finally
			{
				settings.ConflictResolution = strategy;
			}
		}

		private static void CheckManualPinnedConflict(Fixture test)
		{
			var path = CopyFormatFixture(test, 5);
			var repository = test.OpenRepository();
			test.Sync(repository);
			var note = repository.Notes.Single();
			var external = File.ReadAllText(path).Replace("count: 42", "count: 43");
			File.WriteAllText(path, external);
			note.IsPinned = true;
			var context = test.Context;
			var strategy = context.Settings.ConflictResolution;
			INote local = null;
			INote remote = null;
			context.Settings.ConflictResolution = ConflictResolutionStrategyConfig.ManualMerge;
			context.ManualConflict = (left, right) => { local = left; remote = right; };
			try
			{
				test.Sync(repository);
				Check(local != null && local.IsPinned && !remote.IsPinned && !note.IsRemoteSaved,
				      "A pin-only manual conflict did not present both choices.");
				test.Sync(repository);
				Check(File.ReadAllText(path) == external && !note.IsRemoteSaved, "A pending manual conflict published before a choice.");

				note.Title = "Newer local edit";
				Check(!repository.ResolveManualConflict(local, remote, false, true), "A stale dialog overwrote a newer edit.");
				note.Title = remote.Title;
				test.Sync(repository);
				Check(repository.ResolveManualConflict(local, remote, false, true), "The current manual conflict could not be resolved.");
				test.Sync(repository);
				var copy = repository.Notes.Single(n => n.IsConflictNote);
				Check(!note.IsPinned && note.IsRemoteSaved && File.ReadAllText(path) == external &&
				      copy.IsPinned && copy.CreationDate == note.CreationDate && ExtensionMetadata(copy).Contains("count: 42"),
				      "Manual selection or its conflict copy lost metadata.");
			}
			finally
			{
				context.ManualConflict = null;
				context.Settings.ConflictResolution = strategy;
			}
		}

		private static void CheckPinEditDuringUpload(Fixture test)
		{
			var repository = test.OpenRepository();
			var note = repository.CreateNewNote();
			test.Sync(repository);
			var path = test.NotePath(note);
			note.IsPinned = true;
			var context = test.Context;
			var editedDuringUpload = false;
			context.BeforeInvoke = () =>
			{
				if (!File.ReadAllText(path).Contains("\npinned: true\n")) return;
				context.BeforeInvoke = null;
				note.IsPinned = false;
				repository.SaveNote(note);
				editedDuringUpload = true;
			};

			try { test.Sync(repository); }
			finally { context.BeforeInvoke = null; }
			Check(editedDuringUpload && !note.IsPinned && note.IsLocalSaved && !note.IsRemoteSaved && test.ReadNote(path).IsPinned,
			      "Confirming an upload discarded the newer unpin or incorrectly marked it as saved.");
			test.Sync(repository);
			Check(note.IsRemoteSaved && !test.ReadNote(path).IsPinned, "The next sync did not upload the newer unpin.");
		}

		private static void CheckVersionedFileImport(Fixture test)
		{
			var sourceFolder = Path.Combine(Path.GetDirectoryName(test.Folder), "import-source");
			Directory.CreateDirectory(sourceFolder);
			var source = CopyFormatFixture(test, 1, sourceFolder);
			var extensionSource = CopyFormatFixture(test, 5, sourceFolder);
			var legacySource = CopyFormatFixture(test, 3, sourceFolder);
			var original = File.ReadAllBytes(source);
			var plain = Path.Combine(sourceFolder, "text.txt");
			File.WriteAllText(plain, "Plain import.");
			var repository = test.OpenRepository();
			var folder = DirectoryPath.Root().SubDir("imports");
			var note = repository.CreateNoteFromFile(source, folder);
			var withExtension = repository.CreateNoteFromFile(extensionSource, folder);
			var legacy = repository.CreateNoteFromFile(legacySource, folder);
			var plainNote = repository.CreateNoteFromFile(plain, folder);
			Check(note.Path.EqualsWithCase(folder) && note.IsPinned && note.Tags.First() == "server" && note.CreationDate.Year == 2026 &&
			      Path.GetFileNameWithoutExtension(source) != Guid.Parse(note.UniqueName).ToString("N") &&
			      legacy.CreationDate == DateTimeOffset.MinValue && plainNote.CreationDate != DateTimeOffset.MinValue && plainNote.Title == "text",
			      "Import did not copy the versioned fields under a new ID, or changed ordinary text import.");
			test.Sync(repository);
			var published = Path.Combine(test.Folder, "imports", Path.GetFileName(test.NotePath(note)));
			var extensionPublished = Path.Combine(test.Folder, "imports", Path.GetFileName(test.NotePath(withExtension)));
			Check(File.ReadAllBytes(source).SequenceEqual(original) && test.ReadNote(published).CreationDate == note.CreationDate &&
			      ExtensionMetadata(test.ReadNote(extensionPublished)).Contains("count: 42"), "Import modified the source or lost persisted metadata.");
			var invalid = Path.Combine(sourceFolder, "20000000000000000000000000000003.md");
			File.Copy(Path.Combine(test.Context.FormatFixtures, "invalid", Path.GetFileName(invalid)), invalid);
			ExpectIoError(() => repository.CreateNoteFromFile(invalid, folder));
			Check(repository.Notes.Count == 4, "An invalid import left a partial note in the repository.");
		}

		private static void CheckNoOpMetadataSync(Fixture test)
		{
			var path = CopyFormatFixture(test, 1);
			var repository = test.OpenRepository();
			var bytes = File.ReadAllBytes(path);
			var time = new DateTime(2020, 6, 1, 0, 0, 0, DateTimeKind.Utc);
			File.SetLastWriteTimeUtc(path, time);
			using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				test.Sync(repository);
				test.Sync(repository);
			}
			var note = repository.Notes.Single();
			Check(note.ModificationDate.UtcDateTime == time && File.GetLastWriteTimeUtc(path) == time &&
			      File.ReadAllBytes(path).SequenceEqual(bytes), "Reading and re-synchronizing unchanged metadata performed a file write.");

			var later = time.AddDays(1);
			File.SetLastWriteTimeUtc(path, later);
			test.Sync(repository);
			Check(note.ModificationDate.UtcDateTime == later && File.ReadAllBytes(path).SequenceEqual(bytes),
			      "The modification date did not follow mtime or the mtime-only change rewrote the file.");
		}

		private static string CopyFormatFixture(Fixture test, int number, string folder = null)
		{
			var name = "1" + number.ToString("D31") + ".md";
			var path = Path.Combine(folder ?? test.Folder, name);
			File.Copy(Path.Combine(test.Context.FormatFixtures, "valid", name), path);
			return path;
		}

		private static string ExtensionMetadata(INote note)
		{
			return XHelper.ConvertFromC80Base64(note.Serialize().Element("ExtensionMetadata").Value);
		}

		private static void LoadNotesFromLocal(NoteRepository repository)
		{
			Invoke(typeof(NoteRepository).GetMethod("LoadNotesFromLocal", BindingFlags.Instance | BindingFlags.NonPublic), repository);
		}

		private static MethodInfo RemoveOriginalMethod()
		{
			var fileOperations = typeof(FilesystemConnection).Assembly.GetType("AlephNote.Plugins.Filesystem.FilesystemFile", true);
			return fileOperations.GetMethod("RemoveOriginal", BindingFlags.Static | BindingFlags.NonPublic);
		}

		private static string RunDirectory(Guid runId)
		{
			return Path.Combine(Path.GetTempPath(), "AlephNote.FilesystemChecks-" + runId.ToString("N"));
		}

		private static string Document(string text, string tags = null)
		{
			return "---\ntitle: \"Test\"\n" + (tags == null ? "" : "tags: " + tags + "\n") + "---\n" + text;
		}

		private static string NewFolder(string parent, string name)
		{
			return Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
		}

		private static void Check(bool success, string message)
		{
			if (!success) throw new InvalidOperationException(message);
		}

		private static IOException ExpectIoError(Action operation)
		{
			try { operation(); }
			catch (IOException error) { return error; }
			throw new InvalidOperationException("The operation should have failed with an I/O error.");
		}

		private static void Invoke(MethodInfo method, object target, params object[] arguments)
		{
			if (method == null) throw new MissingMethodException("The test seam was not found in the built assembly.");
			try { method.Invoke(target, arguments); }
			catch (TargetInvocationException error) { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); }
		}

		private sealed class Fixture
		{
			public readonly TestContext Context;
			public readonly string Folder;
			public readonly FilesystemConfig Config;
			public readonly FilesystemConnection Connection;
			private readonly RemoteStorageAccount _account;

			public Fixture(TestContext context, string folder)
			{
				Context = context;
				Folder = folder;
				Config = new FilesystemConfig { Folder = folder };
				Connection = new FilesystemConnection(context.GetLogger(), Config);
				_account = new RemoteStorageAccount(Guid.NewGuid(), context.Plugin, Config);
			}

			public NoteRepository OpenRepository(string cacheName = "cache")
			{
				var cache = NewFolder(Folder, cacheName);
				NewFolder(cache, _account.ID.ToString("B"));
				return new NoteRepository(cache, Context, Context.Settings, _account, Context);
			}

			public void Sync(NoteRepository repository)
			{
				var thread = new SynchronizationThread(repository, new[] { Context }, Context.Settings, Context);
				var doSync = typeof(SynchronizationThread).GetMethod("DoSync", BindingFlags.Instance | BindingFlags.NonPublic);
				Invoke(doSync, thread, false);
			}

			public INote ReadNote(string path)
			{
				Scan(NoNotes);
				bool success;
				var note = Connection.DownloadNote(path, out success);
				Check(success, "Expected to read the published note at " + path);
				return note;
			}

			public INote NewNote(string text)
			{
				var note = Context.Plugin.CreateEmptyNote(Connection, Config);
				note.Title = "Test";
				note.Text = text;
				return note;
			}

			public string NotePath(INote note)
			{
				return Path.Combine(Folder, Guid.Parse(note.UniqueName).ToString("N") + ".md");
			}

			public void Scan(List<INote> notes, List<INote> deleted = null)
			{
				Connection.StartSync(Context.Plugin.CreateEmptyRemoteSyncData(), notes, deleted ?? NoNotes);
			}

			public INote CreateSavedNote(string text)
			{
				var note = NewNote(text);
				Scan(new List<INote> { note });
				Upload(note);
				return note;
			}

			public void Upload(INote note)
			{
				INote conflict;
				bool keepDirty;
				var result = Connection.UploadNoteToRemote(ref note, out conflict, out keepDirty, ClientWithConflict);
				Check(result == RemoteUploadResult.Uploaded, "Expected the note to be uploaded.");
				note.ResetRemoteDirty("Test upload completed");
			}
		}

		private sealed class TestContext : IAlephAppContext, IAlephDispatcher, ISynchronizationFeedback, IPluginManager, IProxyFactory
		{
			private readonly AlephLogger _logger = new AlephDummyLoggger();
			private readonly int _testThread = Thread.CurrentThread.ManagedThreadId;
			public readonly FilesystemPlugin Plugin = new FilesystemPlugin();
			public readonly AppSettings Settings;
			public Action BeforeInvoke;
			public Action<INote, INote> ManualConflict;
			public string FormatFixtures;
			public int PinNotifications;

			public TestContext(string root)
			{
				Plugin.Init(_logger);
				PluginManagerSingleton.Register(this);
				LoggerSingleton.Register(_logger);
				Settings = AppSettings.CreateEmpty(Path.Combine(root, "synthetic-settings.xml"));
				Settings.UseRawFolderRepo = false;
				Settings.DoGitMirror = false;
				AlephAppContext.Init(this);
			}

			public IReadonlyAlephSettings GetSettings() { return Settings; }
			public AlephLogger GetLogger() { return _logger; }
			public Tuple<int, int, int, int> GetAppVersion() { return Tuple.Create(0, 0, 0, 0); }
			public bool IsDebugMode { get; set; }
			public IRemotePlugin GetDefaultPlugin() { return Plugin; }
			public IEnumerable<IRemotePlugin> LoadedPlugins { get { return new[] { Plugin }; } }
			public IRemotePlugin GetPlugin(Guid id) { return id == Plugin.GetUniqueID() ? Plugin : null; }
			public void LoadPlugins(string path) { throw new NotSupportedException(); }
			public IProxyFactory GetProxyFactory() { return this; }
			public IWebProxy Build() { return null; }
			public IWebProxy Build(string host, int port) { throw new NotSupportedException(); }
			public IWebProxy Build(string host, int port, string user, string password) { throw new NotSupportedException(); }

			public IDisposable EnableCustomDispatcher() { throw new NotSupportedException(); }
			public void Work() { throw new NotSupportedException(); }
			public void Invoke(Action action)
			{
				if (BeforeInvoke != null) BeforeInvoke();
				action();
			}
			public void BeginInvoke(Action action)
			{
				// Repository timers must not start another sync during this synchronous test.
				if (Thread.CurrentThread.ManagedThreadId == _testThread) action();
			}

			public void StartSync() { }
			public void SyncSuccess(DateTimeOffset now) { }
			public void SyncError(List<Tuple<string, Exception>> errors)
			{
				throw new AggregateException(errors.Select(error => error.Item2));
			}
			public void OnSyncRequest() { }
			public void OnNoteChanged(NoteChangedEventArgs change)
			{
				if (change.PropertyName == "IsPinned") PinNotifications++;
			}
			public void ShowConflictResolutionDialog(INote local, INote remote)
			{
				if (ManualConflict == null) throw new InvalidOperationException("The test should not open a dialog.");
				ManualConflict(local, remote);
			}
		}
	}
}
