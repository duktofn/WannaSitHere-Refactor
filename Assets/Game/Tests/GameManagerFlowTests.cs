using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Game.App;
using Game.App.SaveAndLoad;
using Game.App.Tutorial;
using Game.Core.Booster;
using Game.Core.Board;
using Game.Core.Economy;
using Game.Core.Levels;
using Game.Core.People;
using Game.Events;

namespace Game.Tests.EditMode
{
    public sealed class GameManagerFlowTests
    {
        [Test]
        public async Task PlayLevel_PreparesBeforeTransitionAndPublishesReadyAfterOpen()
        {
            List<string> trace = new List<string>();
            FakeLevelLoader loader = new FakeLevelLoader(trace);
            FakePresentation presentation = new FakePresentation(trace);
            GameManager manager = CreateManager(loader, presentation, new FakeGameDataStore());
            manager.LevelReady += _ => trace.Add("level-ready");

            await manager.PlayLevelAsync();

            CollectionAssert.AreEqual(
                new[] { "prepare", "close", "activate", "show-game", "open", "spawn", "game-audio", "level-ready" },
                trace);
            Assert.AreEqual(1, manager.ActiveLevelNumber);
            Assert.IsNotNull(manager.ActiveLevelManager);
        }

        [Test]
        public async Task FailedPreparation_LeavesCurrentSessionAndProgressUntouched()
        {
            List<string> trace = new List<string>();
            FakeLevelLoader loader = new FakeLevelLoader(trace);
            FakePresentation presentation = new FakePresentation(trace);
            GameManager manager = CreateManager(loader, presentation, new FakeGameDataStore());
            await manager.PlayLevelAsync();
            LevelManager activeLevel = manager.ActiveLevelManager;
            int closeCount = presentation.CloseCount;

            loader.FailPreparation = true;
            await manager.PlayLevelAsync(3);

            Assert.AreSame(activeLevel, manager.ActiveLevelManager);
            Assert.AreEqual(1, manager.ActiveLevelNumber);
            Assert.AreEqual(1, manager.CurrentLevel);
            Assert.AreEqual(closeCount, presentation.CloseCount);
        }

        [Test]
        public async Task RepeatedPlayCommand_IsRejectedWhileTransitionIsInFlight()
        {
            List<string> trace = new List<string>();
            FakeLevelLoader loader = new FakeLevelLoader(trace);
            FakePresentation presentation = new FakePresentation(trace) { BlockFirstClose = true };
            GameManager manager = CreateManager(loader, presentation, new FakeGameDataStore());

            Task firstPlay = manager.PlayLevelAsync();
            Task repeatedPlay = manager.PlayLevelAsync(2);
            await repeatedPlay;

            Assert.AreEqual(1, loader.PrepareCount);
            presentation.ReleaseClose();
            await firstPlay;

            Assert.AreEqual(1, loader.ActivateCount);
            Assert.AreEqual(1, manager.ActiveLevelNumber);
        }

        [Test]
        public async Task HomeCancelsPendingLoadAndReturnsToMenu()
        {
            FakeLevelLoader loader = new FakeLevelLoader(new List<string>());
            FakePresentation presentation = new FakePresentation { BlockFirstClose = true };
            GameManager manager = CreateManager(loader, presentation, new FakeGameDataStore());
            int levelReadyCount = 0;
            manager.LevelReady += _ => levelReadyCount++;

            Task play = manager.PlayLevelAsync();
            Task home = manager.BackToHomeAsync();
            presentation.ReleaseClose();
            await Task.WhenAll(play, home);

            Assert.AreEqual(0, levelReadyCount);
            Assert.AreEqual(0, manager.ActiveLevelNumber);
            Assert.IsNull(manager.ActiveLevelManager);
        }

        [Test]
        public async Task ReplacedLevelOutcomeCannotAdvanceProgression()
        {
            FakeGameDataStore store = new FakeGameDataStore();
            GameManager manager = CreateManager(new FakeLevelLoader(new List<string>()), new FakePresentation(), store);
            await manager.PlayLevelAsync(1);
            LevelManager replacedLevel = manager.ActiveLevelManager;
            await manager.PlayLevelAsync(2);
            int acceptedWins = 0;
            manager.WinAccepted += () => acceptedWins++;

            replacedLevel.CheckAllPersonConditions();

            Assert.AreEqual(0, acceptedWins);
            Assert.AreEqual(2, manager.CurrentLevel);
            Assert.AreEqual(2, manager.ActiveLevelNumber);
        }

        [Test]
        public async Task WinIsAcceptedOnceAndProgressesFromActiveLevel()
        {
            FakeGameDataStore store = new FakeGameDataStore();
            GameManager manager = CreateManager(new FakeLevelLoader(new List<string>()), new FakePresentation(), store);
            await manager.PlayLevelAsync(4);
            int acceptedWins = 0;
            manager.WinAccepted += () => acceptedWins++;

            manager.ForceWin();
            manager.ForceWin();

            Assert.AreEqual(1, acceptedWins);
            Assert.AreEqual(5, manager.CurrentLevel);
            Assert.AreEqual(4, manager.ActiveLevelNumber);
        }

        [Test]
        public async Task RestartAfterWinReloadsActiveLevelWithoutRewindingProgression()
        {
            FakeLevelLoader loader = new FakeLevelLoader(new List<string>());
            GameManager manager = CreateManager(loader, new FakePresentation(), new FakeGameDataStore());
            await manager.PlayLevelAsync(4);
            manager.ForceWin();

            await manager.RestartLevelAsync();

            Assert.AreEqual(4, loader.LastRequestedLevel);
            Assert.AreEqual(4, manager.ActiveLevelNumber);
            Assert.AreEqual(5, manager.CurrentLevel);
        }

        [Test]
        public async Task SpawnCompletionGatesGameplayReadinessAndTutorials()
        {
            FakePresentation presentation = new FakePresentation { BlockSpawn = true };
            GameManager manager = CreateManager(new FakeLevelLoader(null), presentation, new FakeGameDataStore());
            int readyCount = 0;
            int tutorialCount = 0;
            manager.LevelReady += _ => readyCount++;
            manager.TutorialTriggerFired += _ => tutorialCount++;

            Task load = manager.PlayLevelAsync(2);

            Assert.IsFalse(load.IsCompleted);
            Assert.IsFalse(presentation.IsGameplayInputEnabled);
            Assert.AreEqual(0, readyCount);
            Assert.AreEqual(0, tutorialCount);

            presentation.ReleaseSpawn();
            await load;

            Assert.IsTrue(presentation.IsGameplayInputEnabled);
            Assert.AreEqual(1, readyCount);
            Assert.Greater(tutorialCount, 0);
        }

        [Test]
        public async Task WinPanelWaitsForFeedbackWithGameplayDisabled()
        {
            FakePresentation presentation = new FakePresentation { BlockWinFeedback = true };
            GameManager manager = CreateManager(new FakeLevelLoader(null), presentation, new FakeGameDataStore());
            await manager.PlayLevelAsync();
            TaskCompletionSource<bool> win = new TaskCompletionSource<bool>();
            manager.WinAccepted += () => win.TrySetResult(true);

            manager.ForceWin();

            Assert.IsFalse(win.Task.IsCompleted);
            Assert.IsFalse(presentation.IsGameplayInputEnabled);
            presentation.ReleaseWinFeedback();
            await win.Task;
        }

        [Test]
        public async Task RestartDuringWinFeedbackSuppressesOldWinPanel()
        {
            FakePresentation presentation = new FakePresentation { BlockWinFeedback = true };
            GameManager manager = CreateManager(new FakeLevelLoader(null), presentation, new FakeGameDataStore());
            await manager.PlayLevelAsync();
            int winCount = 0;
            manager.WinAccepted += () => winCount++;
            manager.ForceWin();

            await manager.RestartLevelAsync();
            presentation.ReleaseWinFeedback();
            await Task.Yield();

            Assert.AreEqual(0, winCount);
            Assert.IsTrue(presentation.IsGameplayInputEnabled);
        }

        [Test]
        public async Task JumpToLevel_FromWonOrLostOrPlaying_CancelsPendingWorkAndLoadsTargetLevel()
        {
            FakePresentation presentation = new FakePresentation { BlockWinFeedback = true };
            FakeGameDataStore store = new FakeGameDataStore();
            GameManager manager = CreateManager(new FakeLevelLoader(null), presentation, store);
            await manager.PlayLevelAsync(4);
            manager.ForceWin();

            await manager.JumpToLevelAsync(2);
            presentation.ReleaseWinFeedback();
            await Task.Yield();

            Assert.AreEqual(2, manager.CurrentLevel);
            Assert.AreEqual(2, manager.ActiveLevelNumber);
            Assert.AreEqual("Playing", manager.SessionStateName);
            Assert.IsTrue(presentation.IsGameplayInputEnabled);
        }

        [Test]
        public async Task JumpToLevel_CancelsInFlightPlayAndClampsToTotalLevels()
        {
            FakeLevelLoader loader = new FakeLevelLoader(null);
            FakePresentation presentation = new FakePresentation { BlockFirstClose = true };
            GameManager manager = CreateManager(loader, presentation, new FakeGameDataStore());

            Task firstPlay = manager.PlayLevelAsync(1);
            Task jump = manager.JumpToLevelAsync(99);
            presentation.ReleaseClose();
            await Task.WhenAll(firstPlay, jump);

            Assert.AreEqual(5, loader.LastRequestedLevel);
            Assert.AreEqual(5, manager.CurrentLevel);
            Assert.AreEqual(5, manager.ActiveLevelNumber);
            Assert.AreEqual("Playing", manager.SessionStateName);
        }

        [Test]
        public async Task ResetSaveData_DeletesSaveResetsStateAndPreventsQuitOverwrite()
        {
            FakePresentation presentation = new FakePresentation();
            FakeGameDataStore store = new FakeGameDataStore();
            GameManager manager = CreateManager(new FakeLevelLoader(null), presentation, store);

            await manager.PlayLevelAsync(4);
            manager.GrantReward(new Reward { type = ItemType.Gold, amount = 250 });
            manager.SetSoundSettings(25, true);
            manager.SetMusicSettings(40, true);
            manager.ForceWin();

            int resetEvents = 0;
            int latestLevel = 0;
            manager.SaveReset += () => resetEvents++;
            manager.LevelNumberChanged += level => latestLevel = level;

            await manager.ResetSaveDataAsync(new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc));
            manager.SaveGameOnQuit();

            Assert.AreEqual(1, resetEvents);
            Assert.AreEqual(1, store.DeleteCount);
            Assert.IsFalse(store.HasSavedFile);
            Assert.AreEqual(1, manager.CurrentLevel);
            Assert.AreEqual(1, latestLevel);
            Assert.AreEqual(0, manager.ActiveLevelNumber);
            Assert.IsNull(manager.ActiveLevelManager);
            Assert.AreEqual("Home", manager.SessionStateName);
            Assert.AreEqual(0, manager.Inventory.Gold);
            Assert.AreEqual(100, manager.SoundVolume);
            Assert.IsFalse(manager.IsSoundMuted);
            Assert.AreEqual(100, manager.MusicVolume);
            Assert.IsFalse(manager.IsMusicMuted);
            Assert.AreEqual(1, presentation.ClearBoardCount);
            Assert.AreEqual(1, presentation.LastHomeLevel);

            manager.SetLevel(3);
            manager.SaveGameOnQuit();

            Assert.IsTrue(store.HasSavedFile);
            Assert.AreEqual(3, store.GetGameData().currentLevel);
        }

        [Test]
        public async Task ResetSaveData_RestoresFirstTimePlayingTutorialTrigger()
        {
            FakeGameDataStore store = new FakeGameDataStore(new GameData
            {
                IsFirstTimePlaying = false,
                IsTutorialCompleted = true,
                currentLevel = 5,
                currentSoundVolume = 100,
                currentMusicVolume = 100
            });
            GameManager manager = CreateManager(new FakeLevelLoader(null), new FakePresentation(), store);
            List<TutorialTrigger> triggers = new List<TutorialTrigger>();
            manager.TutorialTriggerFired += t => triggers.Add(t);

            await manager.PlayLevelAsync(1);
            CollectionAssert.DoesNotContain(triggers, TutorialTrigger.FirstTimePlaying);

            triggers.Clear();
            await manager.ResetSaveDataAsync(new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc));
            await manager.PlayLevelAsync(1);

            CollectionAssert.Contains(triggers, TutorialTrigger.FirstTimePlaying);
        }

        private static GameManager CreateManager(
            FakeLevelLoader loader,
            FakePresentation presentation,
            IGameDataStore store)
        {
            return new GameManager(new GameManagerConfig(), loader, presentation, saveLoad: store);
        }

        private sealed class FakeGameDataStore : IGameDataStore
        {
            private GameData _data;
            public int DeleteCount { get; private set; }
            public bool HasSavedFile { get; private set; }

            public FakeGameDataStore()
                : this(CreateFreshData())
            {
            }

            public FakeGameDataStore(GameData initialData)
            {
                _data = initialData;
            }

            public GameData GetGameData() => _data;

            public void SaveGameData(GameData data)
            {
                _data = data;
                HasSavedFile = true;
            }

            public void DeleteGameData()
            {
                DeleteCount++;
                HasSavedFile = false;
                _data = CreateFreshData();
            }

            private static GameData CreateFreshData()
            {
                return new GameData
                {
                    IsFirstTimePlaying = true,
                    IsTutorialCompleted = false,
                    currentLevel = 1,
                    currentSoundVolume = 100,
                    currentMusicVolume = 100
                };
            }
        }

        private sealed class FakeLevelLoader : ILevelLoader
        {
            private readonly List<string> _trace;
            public bool FailPreparation;
            public int PrepareCount;
            public int ActivateCount;
            public int LastRequestedLevel;
            public int TotalLevels => 5;

            public FakeLevelLoader(List<string> trace)
            {
                _trace = trace;
            }

            public bool TryPrepare(int levelNumber, out IPreparedLevel preparedLevel, out string error)
            {
                PrepareCount++;
                LastRequestedLevel = levelNumber;
                _trace?.Add("prepare");
                preparedLevel = null;
                error = null;
                if (FailPreparation)
                {
                    error = "Test preparation failure.";
                    return false;
                }

                preparedLevel = new PreparedLevel();
                return true;
            }

            public void Activate(IPreparedLevel preparedLevel, LevelManager levelManager)
            {
                ActivateCount++;
                _trace?.Add("activate");
            }

            private sealed class PreparedLevel : IPreparedLevel
            {
                public int CatalogIndex => 0;
                public LevelRuntimeData RuntimeData => new LevelRuntimeData(
                    5,
                    new Grid<Game.Core.Board.CellRuntimeData>(new UnityEngine.Vector2Int(1, 1)),
                    new Grid<Game.Core.Board.CellRuntimeData>(new UnityEngine.Vector2Int(1, 1)));
            }
        }

        private sealed class FakePresentation : IGamePresentation
        {
            private readonly List<string> _trace;
            private readonly TaskCompletionSource<bool> _closeRelease = new TaskCompletionSource<bool>();
            private readonly TaskCompletionSource<bool> _spawnRelease = new TaskCompletionSource<bool>();
            private readonly TaskCompletionSource<bool> _winRelease = new TaskCompletionSource<bool>();

            public bool BlockFirstClose;
            public bool BlockSpawn;
            public bool BlockWinFeedback;
            public int CloseCount;
            public int ClearBoardCount;
            public int LastHomeLevel;
            public bool IsGameplayInputEnabled { get; private set; } = true;

            public FakePresentation(List<string> trace = null)
            {
                _trace = trace;
            }

            public async Task CloseTransitionAsync(CancellationToken cancellationToken)
            {
                CloseCount++;
                _trace?.Add("close");
                if (BlockFirstClose && CloseCount == 1)
                    await _closeRelease.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }

            public Task OpenTransitionAsync(CancellationToken cancellationToken)
            {
                _trace?.Add("open");
                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }

            public void SetGameplayInputEnabled(bool enabled) => IsGameplayInputEnabled = enabled;
            public async Task PlayLevelSpawnAsync(CancellationToken cancellationToken)
            {
                _trace?.Add("spawn");
                if (BlockSpawn)
                    await _spawnRelease.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }

            public async Task PlayWinFeedbackAsync(CancellationToken cancellationToken)
            {
                if (BlockWinFeedback)
                    await _winRelease.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }

            public void ReleaseSpawn() => _spawnRelease.TrySetResult(true);
            public void ReleaseWinFeedback() => _winRelease.TrySetResult(true);
            public void ShowGameScreen(int levelNumber) => _trace?.Add("show-game");
            public void ShowHomeScreen(int levelNumber) => LastHomeLevel = levelNumber;
            public void ClearBoard() => ClearBoardCount++;
            public void EnterGameAudio() => _trace?.Add("game-audio");
            public void EnterHomeAudio() { }
            public void ApplyAudioSettings(int soundVolume, bool soundMuted, int musicVolume, bool musicMuted) { }
            public void PlayAudioCue(AudioCueId cue) { }
            public Task PlayPaidContinueFeedbackAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public void RaiseItemReceived(Reward reward) { }
            public void RaiseItemSpent(Reward reward) { }
            public void RefreshShop() { }
            public void RefreshLoginRewards(
                IReadOnlyList<Reward> weeklyRewards,
                int loginDay,
                bool weeklyRewardClaimed,
                Reward dailyReward,
                bool dailyRewardClaimed) { }
            public void RevertMove(MoveRecord record) { }
            public void PlayRemoveFeedback(PersonRuntimeData person) { }
            public void ReportLoadFailure(string error) { }

            public void ReleaseClose()
            {
                _closeRelease.TrySetResult(true);
            }
        }
    }
}
