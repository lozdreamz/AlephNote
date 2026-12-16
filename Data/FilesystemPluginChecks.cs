using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Xml.Linq;
using AlephNote.Common.Network;
using AlephNote.Common.Plugins;
using AlephNote.Common.Repository;
using AlephNote.Common.Settings;
using AlephNote.Common.Shortcuts;
using AlephNote.Common.Util;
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
			var cases = new Action<Fixture>[]
			{
				CheckLegacyUpdateSettings,
				CheckDestinationAppearsAfterScan,
				CheckMoveRollsBack,
				CheckFailedRollbackLeavesRecoveryFile,
				CheckInterruptedProcess,
				CheckChangedOrLockedFileCannotBeDeleted,
				CheckLockAndExternalEditConflict,
				CheckLocalEditDuringUpload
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
			var cache = NewFolder(test.Folder, "cache");
			var account = new RemoteStorageAccount(Guid.NewGuid(), test.Context.Plugin, test.Config);
			NewFolder(cache, account.ID.ToString("B"));
			var context = test.Context;
			var repository = new NoteRepository(cache, context, context.Settings, account, context);
			var thread = new SynchronizationThread(repository, new[] { context }, context.Settings, context);
			var doSync = typeof(SynchronizationThread).GetMethod("DoSync", BindingFlags.Instance | BindingFlags.NonPublic);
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
				Invoke(doSync, thread, false);
			}
			finally
			{
				context.BeforeInvoke = null;
			}
			Check(editedDuringUpload, "The edit was not injected between upload and acknowledgement.");
			Check(note.Text == "newer revision" && !note.IsRemoteSaved, "Acknowledgement discarded the newer local edit.");
			Check(File.ReadAllText(path).EndsWith("first revision", StringComparison.Ordinal), "The first upload did not publish its snapshot.");

			Invoke(doSync, thread, false);
			Check(note.IsRemoteSaved && File.ReadAllText(path).EndsWith("newer revision", StringComparison.Ordinal), "The next sync did not upload the newer edit.");
			Check(Directory.GetFiles(test.Folder, "*.md").Length == 1, "The edit created another Markdown file.");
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

		private static string Document(string text)
		{
			return "---\ntitle: \"Test\"\n---\n" + text;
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

			public Fixture(TestContext context, string folder)
			{
				Context = context;
				Folder = folder;
				Config = new FilesystemConfig { Folder = folder };
				Connection = new FilesystemConnection(context.GetLogger(), Config);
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
			public void OnNoteChanged(NoteChangedEventArgs error) { }
			public void ShowConflictResolutionDialog(string id, string text1, string title1, List<string> tags1, DirectoryPath path1,
				string text2, string title2, List<string> tags2, DirectoryPath path2)
			{
				throw new InvalidOperationException("The test should not open a dialog.");
			}
		}
	}
}
