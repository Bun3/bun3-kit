#nullable enable
#pragma warning disable CS0618
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Bun3.Gameplay.Editor.Tags;
using Bun3.Gameplay.Tags;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
#if UNITY_6000_3_OR_NEWER
using TreeViewState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#endif


namespace Bun3.Gameplay.Unity.Tests
{
    /// <summary>Verifies the gameplay tag catalog editor window behavior.</summary>
    [TestFixture]
    internal sealed class GameplayTagCatalogWindowTests
    {
        private string _temporaryDirectory = null!;

        /// <summary>Prepares an isolated temp catalog directory per test.</summary>
        [SetUp]
        public void SetUp()
        {
            _temporaryDirectory = Path.Combine(
                Path.GetTempPath(),
                "bun3-tag-window-tests-" + Guid.NewGuid().ToString("N")
            );
            Directory.CreateDirectory(_temporaryDirectory);
            ImportConflictProvider.ExternalSourceMetadataPathsValue = Array.Empty<string>();
        }

        /// <summary>Cleans up the temp catalog directory created by the test.</summary>
        [TearDown]
        public void TearDown()
        {
            ImportConflictProvider.ExternalSourceMetadataPathsValue = Array.Empty<string>();
            if (Directory.Exists(_temporaryDirectory))
            {
                Directory.Delete(_temporaryDirectory, true);
            }
        }

        /// <summary>Verifies the editor window opens even without a loaded catalog.</summary>
        [Test]
        public void Window_opens_without_loading_a_catalog()
        {
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                Assert.That(window.titleContent.text, Is.EqualTo("Gameplay Tags"));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies configuring the catalog reopens the workspace while preserving the dirty game source and selection.</summary>
        [Test]
        public void Configure_catalog_preserves_dirty_session_and_selection_while_refreshing_workspace()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            GameplayTagCatalogFileAdapter.CreateGameSource(path);
            string? configuredId = null;
            var controller = CreateControllerWithSettings(
                path,
                () => configuredId,
                value => configuredId = GameplayTagCatalogId.Require(value, nameof(value))
            );
            controller.Add("State.Dead");

            controller.ConfigureCatalog("Jurassic Paradise");

            Assert.That(configuredId, Is.EqualTo("jurassic-paradise"));
            Assert.That(controller.RequiresCatalogConfiguration, Is.False);
            Assert.That(controller.IsDirty, Is.True);
            Assert.That(controller.SelectedPath, Is.EqualTo("state.dead"));
            Assert.That(controller.Session!.Serialize(), Does.Contain("state.dead"));
        }

        /// <summary>Verifies a catalog settings save failure rolls back the workspace, dirty session, and selection.</summary>
        [Test]
        public void Configure_catalog_failure_restores_workspace_session_dirty_and_selection()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            GameplayTagCatalogFileAdapter.CreateGameSource(path);
            var expectedError = new InvalidOperationException("forced settings save failure");
            var controller = CreateControllerWithSettings(path, () => null, _ => throw expectedError);
            controller.Add("State.Dead");
            var workspace = controller.Workspace;
            var serialized = controller.Session!.Serialize();

            var succeeded = controller.TryExecute(
                () => controller.ConfigureCatalog("Jurassic Paradise"),
                out var error
            );

            Assert.That(succeeded, Is.False);
            Assert.That(error, Is.SameAs(expectedError));
            AssertWorkspaceState(controller.Workspace, workspace);
            Assert.That(controller.Session!.Serialize(), Is.EqualTo(serialized));
            Assert.That(controller.IsDirty, Is.True);
            Assert.That(controller.SelectedSourceId, Is.EqualTo("game"));
            Assert.That(controller.SelectedPath, Is.EqualTo("state.dead"));
        }

        /// <summary>Verifies the window requires the inline catalog setup box only when unconfigured.</summary>
        [Test]
        public void Configure_box_policy_turns_off_after_catalog_settings_are_saved()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            GameplayTagCatalogFileAdapter.CreateGameSource(path);
            string? configuredId = null;
            var controller = CreateControllerWithSettings(
                path,
                () => configuredId,
                value => configuredId = GameplayTagCatalogId.Require(value, nameof(value))
            );
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                AttachController(window, controller);

                Assert.That(window.RequiresCatalogConfiguration, Is.True);

                Assert.That(window.ConfigureCatalog("Jurassic Paradise"), Is.True);

                Assert.That(window.RequiresCatalogConfiguration, Is.False);
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies an invalid catalog ID shows the warning once and preserves controller state.</summary>
        [Test]
        public void Invalid_catalog_id_reports_one_configure_warning_without_changing_controller_state()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            GameplayTagCatalogFileAdapter.CreateGameSource(path);
            var controller = CreateControllerWithSettings(
                path,
                () => null,
                value => GameplayTagCatalogId.Require(value, nameof(value))
            );
            controller.Add("State.Dead");
            var workspace = controller.Workspace;
            var serialized = controller.Session!.Serialize();
            var warningCount = 0;
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                AttachController(window, controller);
                window.SetConfigureWarningHandler(
                    (title, message) =>
                    {
                        warningCount++;
                        Assert.That(title, Is.EqualTo("Configure GameplayTag Catalog"));
                        Assert.That(message, Does.Contain("ASCII letter or digit"));
                    }
                );

                var succeeded = window.ConfigureCatalog("---");

                Assert.That(succeeded, Is.False);
                Assert.That(warningCount, Is.EqualTo(1));
                AssertWorkspaceState(controller.Workspace, workspace);
                Assert.That(controller.Session!.Serialize(), Is.EqualTo(serialized));
                Assert.That(controller.IsDirty, Is.True);
                Assert.That(controller.SelectedPath, Is.EqualTo("state.dead"));
                Assert.That(controller.RequiresCatalogConfiguration, Is.True);
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies the inline button opens the exact Gameplay Tags project settings path.</summary>
        [Test]
        public void Open_project_settings_uses_the_gameplay_tags_settings_path()
        {
            string? openedPath = null;

            GameplayTagCatalogWindow.OpenProjectSettings(path => openedPath = path);

            Assert.That(openedPath, Is.EqualTo("Project/Gameplay Tags"));
        }

        /// <summary>Verifies a tree row comment is exposed as the label tooltip.</summary>
        [Test]
        public void Tree_row_label_exposes_the_comment_as_a_tooltip()
        {
            var row = new GameplayTagTreeRowModel(
                id: 3,
                parentId: 2,
                runtimeIndex: 2,
                sourceId: "game",
                displayName: "",
                path: "State.Dead",
                comment: "Knocked out",
                isSourceRoot: false,
                isExplicit: true,
                isReadOnly: false,
                directMatch: true
            );

            var content = GameplayTagTreeView.CreateLabelContent(row);

            Assert.That(content.text, Is.EqualTo("Dead"));
            Assert.That(content.tooltip, Is.EqualTo("Knocked out"));
        }

        /// <summary>Verifies a read-only source root shows its state without polluting canonical tag labels.</summary>
        [Test]
        public void Readonly_source_root_label_is_visible_without_polluting_tag_segments()
        {
            var root = new GameplayTagTreeRowModel(
                id: 1,
                parentId: 0,
                runtimeIndex: 0,
                sourceId: "bun3.gameplay",
                displayName: "Bun3.Gameplay",
                path: string.Empty,
                comment: string.Empty,
                isSourceRoot: true,
                isExplicit: false,
                isReadOnly: true,
                directMatch: false
            );
            var tag = new GameplayTagTreeRowModel(
                id: 2,
                parentId: 1,
                runtimeIndex: 1,
                sourceId: "bun3.gameplay",
                displayName: "jump",
                path: "ability.jump",
                comment: "framework jump",
                isSourceRoot: false,
                isExplicit: true,
                isReadOnly: true,
                directMatch: false
            );

            var rootContent = GameplayTagTreeView.CreateLabelContent(root);
            var tagContent = GameplayTagTreeView.CreateLabelContent(tag);

            Assert.That(rootContent.text, Is.EqualTo("Bun3.Gameplay  [Read Only]"));
            Assert.That(rootContent.tooltip, Does.Contain("bun3.gameplay").And.Contain("read-only"));
            Assert.That(tagContent.text, Is.EqualTo("jump"));
            Assert.That(tagContent.text, Does.Not.Contain("Read Only"));
            Assert.That(tagContent.tooltip, Is.EqualTo("framework jump"));
        }

        /// <summary>Verifies tree row labels start after the foldout and hierarchy indent.</summary>
        [Test]
        public void Tree_row_label_starts_after_the_foldout_indent()
        {
            var rowRect = new UnityEngine.Rect(12f, 8f, 240f, 18f);
            const float childBearingRowContentIndent = 46f;

            var labelRect = GameplayTagTreeRowGeometry.CalculateLabelRect(rowRect, childBearingRowContentIndent);

            Assert.That(labelRect.xMin, Is.EqualTo(rowRect.xMin + childBearingRowContentIndent));
            Assert.That(labelRect.xMax, Is.EqualTo(rowRect.xMax));
        }

        /// <summary>Verifies a redirect row shows the full path untruncated and also exposes it as a tooltip.</summary>
        [Test]
        public void Redirect_row_shows_the_full_path_pair_as_text_and_tooltip()
        {
            var content = GameplayTagCatalogWindow.CreateRedirectContent(
                new GameplayTagRedirectRowModel(
                    "bun3.gameplay",
                    "Bun3.Gameplay",
                    "State.Movement.Sprinting",
                    "State.Movement.Running",
                    isReadOnly: true,
                    isShadowed: true
                )
            );

            Assert.That(content.text, Is.EqualTo("State.Movement.Sprinting  →  State.Movement.Running"));
            Assert.That(
                content.tooltip,
                Does.Contain("Bun3.Gameplay").And.Contain("bun3.gameplay").And.Contain("active tag takes priority")
            );
            Assert.That(content.image, Is.Not.Null);
        }

        /// <summary>Verifies only selected candidates are removed and the window becomes dirty.</summary>
        [Test]
        public void Bulk_cleanup_removes_only_selected_sources_and_marks_the_window_dirty()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            File.WriteAllText(
                path,
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"State.Dead\",\"comment\":\"\"}],"
                    + "\"redirects\":[{\"from\":\"State.Killed\",\"to\":\"State.Dead\"},"
                    + "{\"from\":\"State.Gone\",\"to\":\"State.Dead\"}]}"
            );
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, path);
                var result = GameplayTagReferenceSearchResult.Complete(Array.Empty<GameplayTagReferenceMatch>());

                var applied = window.TryApplyBulkCleanup(result, candidates =>
                    new[]
                    {
                        candidates.Single(source => source == "state.gone")
                    }
                );

                Assert.That(applied, Is.True);
                Assert.That(controller.IsDirty, Is.True);
                Assert.That(controller.Session!.Serialize(), Does.Contain("state.killed"));
                Assert.That(controller.Session.Serialize(), Does.Not.Contain("state.gone"));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies an incomplete search does not open the cleanup selector.</summary>
        [Test]
        public void Incomplete_bulk_scan_never_opens_the_cleanup_selector()
        {
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            var selectorCalls = 0;
            try
            {
                var applied = window.TryApplyBulkCleanup(
                    GameplayTagReferenceSearchResult.Incomplete(true, Array.Empty<string>()),
                    candidates =>
                    {
                        selectorCalls++;
                        return candidates;
                    }
                );

                Assert.That(applied, Is.False);
                Assert.That(selectorCalls, Is.Zero);
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies selecting no candidates leaves the session clean.</summary>
        [Test]
        public void Bulk_cleanup_without_a_selection_leaves_the_session_clean()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            File.WriteAllText(
                path,
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"State.Dead\",\"comment\":\"\"}],"
                    + "\"redirects\":[{\"from\":\"State.Killed\",\"to\":\"State.Dead\"}]}"
            );
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, path);

                var applied = window.TryApplyBulkCleanup(
                    GameplayTagReferenceSearchResult.Complete(Array.Empty<GameplayTagReferenceMatch>()),
                    _ => Array.Empty<string>()
                );

                Assert.That(applied, Is.False);
                Assert.That(controller.IsDirty, Is.False);
                Assert.That(controller.Session!.Serialize(), Does.Contain("state.killed"));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies search expansion is temporary and normal expansion state and scroll position are restored.</summary>
        [Test]
        public void Search_expansion_is_temporary_and_normal_expansion_and_scroll_are_restored()
        {
            var state = new TreeViewState
            {
                scrollPos = new UnityEngine.Vector2(23f, 47f)
            };
            var tree = new GameplayTagTreeView(state);
            var session = GameplayTagCatalogEditSession.Open(
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"State.Dead.Ghost\",\"comment\":\"\"},"
                    + "{\"name\":\"Ability.Jump\",\"comment\":\"\"}]}"
            );
            var model = new GameplayTagTreeModel(session);
            var abilityId = model.Rows.Single(row => row.Path == "ability").Index;
            var stateId = model.Rows.Single(row => row.Path == "state").Index;
            var deadId = model.Rows.Single(row => row.Path == "state.dead").Index;
            tree.SetRows(model.Rows, isFiltering: false);
            tree.SetExpanded(abilityId, true);
            tree.SetExpanded(stateId, false);

            tree.SetRows(model.Filter("Ghost"), isFiltering: true);
            Assert.That(tree.IsExpanded(stateId), Is.True);
            Assert.That(tree.IsExpanded(deadId), Is.True);

            tree.SetRows(model.Rows, isFiltering: false);
            Assert.That(tree.IsExpanded(abilityId), Is.True);
            Assert.That(tree.IsExpanded(stateId), Is.False);
            Assert.That(state.scrollPos, Is.EqualTo(new UnityEngine.Vector2(23f, 47f)));
        }

        /// <summary>Verifies selection sync expands only collapsed ancestors to reveal the selected row.</summary>
        [Test]
        public void Synchronize_selection_expands_the_collapsed_ancestors_of_the_selected_tag()
        {
            var tree = new GameplayTagTreeView(new TreeViewState());
            var session = GameplayTagCatalogEditSession.Open(
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"State.Dead.Ghost\",\"comment\":\"\"},"
                    + "{\"name\":\"Ability.Jump\",\"comment\":\"\"}]}"
            );
            var model = new GameplayTagTreeModel(session);
            var abilityId = model.Rows.Single(row => row.Path == "ability").Index;
            var stateId = model.Rows.Single(row => row.Path == "state").Index;
            var deadId = model.Rows.Single(row => row.Path == "state.dead").Index;
            tree.SetRows(model.Rows, isFiltering: false);
            tree.SetExpanded(abilityId, false);
            tree.SetExpanded(stateId, false);
            tree.SetExpanded(deadId, false);

            tree.SynchronizeSelection("state.dead.ghost");

            Assert.That(tree.IsExpanded(stateId), Is.True);
            Assert.That(tree.IsExpanded(deadId), Is.True);
            Assert.That(tree.IsExpanded(abilityId), Is.False);
        }

        /// <summary>Verifies source permissions and explicitness precisely restrict the context action set.</summary>
        [Test]
        public void Context_actions_follow_source_permissions_and_explicit_ownership()
        {
            const GameplayTagTreeAction commonWritable =
                GameplayTagTreeAction.Rename
                | GameplayTagTreeAction.EditComment
                | GameplayTagTreeAction.AddSubTag
                | GameplayTagTreeAction.Copy
                | GameplayTagTreeAction.FindReferences;
            const GameplayTagTreeAction readOnly = GameplayTagTreeAction.Copy | GameplayTagTreeAction.FindReferences;

            Assert.That(
                GameplayTagTreeView.GetAvailableActions(
                    CreateTreeRow("game", "state.dead", isSourceRoot: false, isExplicit: true, isReadOnly: false)
                ),
                Is.EqualTo(commonWritable | GameplayTagTreeAction.Delete)
            );
            Assert.That(
                GameplayTagTreeView.GetAvailableActions(
                    CreateTreeRow("game", "state", isSourceRoot: false, isExplicit: false, isReadOnly: false)
                ),
                Is.EqualTo(commonWritable)
            );
            Assert.That(
                GameplayTagTreeView.GetAvailableActions(
                    CreateTreeRow("bun3.gameplay", "state.dead", false, true, true)
                ),
                Is.EqualTo(readOnly)
            );
            Assert.That(
                GameplayTagTreeView.GetAvailableActions(
                    CreateTreeRow("game", "", isSourceRoot: true, isExplicit: false, isReadOnly: false)
                ),
                Is.EqualTo(GameplayTagTreeAction.None)
            );
        }

        /// <summary>Verifies only write actions are disabled in an invalid workspace.</summary>
        [Test]
        public void Invalid_workspace_removes_mutations_from_writable_rows_but_keeps_copy_and_reference_actions()
        {
            var writable = new GameplayTagTreeRowModel(
                id: 2,
                parentId: 1,
                runtimeIndex: 1,
                sourceId: "game",
                displayName: "jump",
                path: "ability.jump",
                comment: string.Empty,
                isSourceRoot: false,
                isExplicit: true,
                isReadOnly: false,
                directMatch: false
            );

            var actions = GameplayTagTreeView.GetAvailableActions(writable, canEditGameSource: false);

            Assert.That(actions, Is.EqualTo(GameplayTagTreeAction.Copy | GameplayTagTreeAction.FindReferences));
        }

        /// <summary>Verifies each diagnostic opens only its known local source and offers no open action for provider errors.</summary>
        [Test]
        public void Diagnostics_panel_opens_each_exact_known_local_source_and_suppresses_provider_errors()
        {
            var gamePath = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            File.WriteAllText(gamePath, "{ malformed", new UTF8Encoding(false));
            var malformedGame = GameplayTagEditorWorkspace.Open(ResolveWithImportConflictProvider(gamePath), gamePath);
            var gameDiagnostic = malformedGame.DiagnosticEntries.First(diagnostic =>
                diagnostic.Message.Contains("B3TAG3003")
            );
            string? openedPath = null;

            Assert.That(GameplayTagDiagnosticsPanel.OpenSource(gameDiagnostic, path => openedPath = path), Is.True);
            Assert.That(openedPath, Is.EqualTo(Path.GetFullPath(gamePath)));

            File.WriteAllText(gamePath, "{\"schemaVersion\":1,\"tags\":[],\"redirects\":[]}", new UTF8Encoding(false));
            WriteExternalSource("ability.jump");
            var externalPath = ImportConflictProvider.ExternalSourceMetadataPathsValue.Single();
            File.WriteAllText(externalPath, "{ malformed", new UTF8Encoding(false));
            var malformedExternal = GameplayTagEditorWorkspace.Open(
                ResolveWithImportConflictProvider(gamePath),
                gamePath
            );
            var externalDiagnostic = malformedExternal.DiagnosticEntries.Single(diagnostic =>
                diagnostic.Message.Contains("B3TAG3003")
            );

            openedPath = null;
            Assert.That(GameplayTagDiagnosticsPanel.OpenSource(externalDiagnostic, path => openedPath = path), Is.True);
            Assert.That(openedPath, Is.EqualTo(Path.GetFullPath(externalPath)));

            var providerError = GameplayTagEditorWorkspace.Open(
                new GameplayTagBuildContextResolution(
                    null,
                    new[]
                    {
                        "B3TAG3001: provider missing"
                    },
                    permitsGameOnlyValidation: true
                ),
                gamePath
            );
            var providerDiagnostic = providerError.DiagnosticEntries.Single();
            var providerOpenCount = 0;

            Assert.That(GameplayTagDiagnosticsPanel.CanOpenSource(providerDiagnostic), Is.False);
            Assert.That(GameplayTagDiagnosticsPanel.OpenSource(providerDiagnostic, _ => providerOpenCount++), Is.False);
            Assert.That(providerOpenCount, Is.Zero);

            GameplayTagDiagnosticsPanel.CopyDetails(providerError.Diagnostics);
            AssertClipboardEquals("B3TAG3001: provider missing");
        }

        /// <summary>Verifies the selection key restores the exact row even when the same canonical path exists in multiple sources.</summary>
        [Test]
        public void Selection_synchronization_uses_source_id_and_canonical_path()
        {
            var tree = new GameplayTagTreeView(new TreeViewState());
            var packageRoot = CreateTreeRow("bun3.gameplay", "", true, false, true, id: 1, parentId: 0);
            var packageTag = CreateTreeRow("bun3.gameplay", "ability.jump", false, true, true, id: 2, parentId: 1);
            var gameRoot = CreateTreeRow("game", "", true, false, false, id: 3, parentId: 0);
            var gameTag = CreateTreeRow("game", "ability.jump", false, true, false, id: 4, parentId: 3);
            tree.SetRows(new[]
            {
                packageRoot,
                packageTag,
                gameRoot,
                gameTag
            }, isFiltering: false);

            tree.SynchronizeSelection(new GameplayTagTreeSelectionKey("game", "ability.jump"));

            Assert.That(tree.GetSelection(), Is.EqualTo(new[]
            {
                4
            }));
        }

        /// <summary>Verifies the tag editor uses the new Gameplay menu path.</summary>
        [Test]
        public void Tag_editor_uses_the_gameplay_menu_path()
        {
            var method = typeof(GameplayTagCatalogWindow).GetMethod(
                nameof(GameplayTagCatalogWindow.OpenWindow),
                BindingFlags.Public | BindingFlags.Static
            )!;
            var menu = method.GetCustomAttribute<MenuItem>()!;
            Assert.That(menu.menuItem, Is.EqualTo("Gameplay/Tag Editor"));
        }

        /// <summary>Verifies a rename request splits the read-only parent from the editable segment.</summary>
        /// <param name="path">Full tag path to rename.</param>
        /// <param name="expectedParent">Expected read-only parent path.</param>
        /// <param name="expectedSegment">Expected editable last segment.</param>
        [TestCase("State", "", "state")]
        [TestCase("State.Movement.Run", "state.movement", "run")]
        public void Rename_dialog_request_separates_the_readonly_parent_and_editable_segment(
            string path,
            string expectedParent,
            string expectedSegment
        )
        {
            var request = GameplayTagEditDialog.CreateRenameRequest(path);
            Assert.That(request.ParentPath, Is.EqualTo(expectedParent));
            Assert.That(request.InitialValue, Is.EqualTo(expectedSegment));
        }

        [Test]
        public void Shadowed_rename_warning_lists_the_active_old_paths()
        {
            var warning = GameplayTagEditDialog.FormatShadowedRenameWarning(
                new GameplayTagRenameResult("ability.leap", new[]
                {
                    "ability",
                    "ability.jump"
                })
            );

            Assert.That(warning, Does.Contain("ability"));
            Assert.That(warning, Does.Contain("ability.jump"));
            Assert.That(warning, Does.Contain("remain active"));
        }

        /// <summary>Verifies Add Sub-Tag only fills the input and Copy Tag copies the full path.</summary>
        [Test]
        public void Add_sub_tag_only_prefills_the_add_form_and_copy_uses_the_full_path()
        {
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            var previousClipboard = EditorGUIUtility.systemCopyBuffer;
            try
            {
                AttachController(
                    window,
                    new GameplayTagCatalogWindowController(
                        Path.Combine(_temporaryDirectory, "MissingGameplayTags.json"),
                        ResolveWithoutProvider,
                        _ =>
                        {
                        }
                    )
                );
                window.PrepareSubTag("State.Movement");
                Assert.That(GetPrivateString(window, "_newTagName"), Is.EqualTo("State.Movement."));
                Assert.That(GetController(window).Session, Is.Null);

                window.CopyTag("State.Movement");
                AssertClipboardEquals("State.Movement");
            }
            finally
            {
                EditorGUIUtility.systemCopyBuffer = previousClipboard;
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies an approved comment edit promotes an implied parent to an explicit authoring row.</summary>
        /// <param name="comment">Comment value to apply.</param>
        [TestCase("")]
        [TestCase("State root")]
        public void Accepted_comment_edit_promotes_an_implicit_parent(string comment)
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, path);
                controller.Add("State.Dead");

                window.ApplyComment("State", GameplayTagTextEditResult.Accept(comment));

                Assert.That(controller.Session!.Tags.Any(row => row.Name == "state"), Is.True);
                Assert.That(controller.Session.Tags.Single(row => row.Name == "state").Comment, Is.EqualTo(comment));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies a rejected edit result leaves the session untouched.</summary>
        [Test]
        public void Cancelled_edit_results_leave_the_session_untouched()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, path);
                controller.Add("State.Dead");
                var before = controller.Session!.Serialize();

                window.ApplyComment("State", GameplayTagTextEditResult.Cancelled);
                window.ApplyRename("State.Dead", GameplayTagTextEditResult.Cancelled);

                Assert.That(controller.Session!.Serialize(), Is.EqualTo(before));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies an approved rename changes only the last segment and moves selection to the new path.</summary>
        [Test]
        public void Accepted_rename_changes_only_the_last_segment()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, path);
                controller.Add("State.Movement.Run");

                window.ApplyRename("State.Movement", GameplayTagTextEditResult.Accept("Motion"));

                Assert.That(controller.Session!.Serialize(), Does.Contain("state.motion.run"));
                Assert.That(controller.SelectedPath, Is.EqualTo("state.motion"));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies the tree context action event is wired to the window exactly once.</summary>
        [Test]
        public void Tree_context_actions_are_wired_to_the_window_exactly_once()
        {
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var previousClipboard = EditorGUIUtility.systemCopyBuffer;
                try
                {
                    var controller = AttachController(window, Path.Combine(_temporaryDirectory, "GameplayTags.json"));
                    controller.Add("State.Dead");
                    RefreshTree(window);
                    var tree = GetTree(window);
                    var row = new GameplayTagTreeModel(controller.Session!)
                        .Filter(string.Empty)
                        .Single(candidate => candidate.Path == "state.dead");

                    tree.RequestAction(GameplayTagTreeAction.AddSubTag, row.Index);
                    Assert.That(GetPrivateString(window, "_newTagName"), Is.EqualTo("state.dead."));

                    tree.RequestAction(GameplayTagTreeAction.Copy, row.Index);
                    AssertClipboardEquals("state.dead");
                }
                finally
                {
                    EditorGUIUtility.systemCopyBuffer = previousClipboard;
                }
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies leaf and subtree deletion open their distinct confirmation dialogs once and propagate cancellation.</summary>
        /// <param name="hasDescendants">Whether child tags exist.</param>
        /// <param name="expectedTitle">Expected dialog title.</param>
        /// <param name="expectedMessage">Expected dialog message.</param>
        /// <param name="expectedConfirm">Expected confirm button text.</param>
        [TestCase(false, "Delete Gameplay Tag", "Delete the selected gameplay tag?", "Delete Tag")]
        [TestCase(
            true,
            "Delete Gameplay Tag Subtree",
            "The selected tag has descendants. Delete the full subtree?",
            "Delete Subtree"
        )]
        public void Delete_confirmation_invokes_the_matching_dialog_once_and_honors_cancel(
            bool hasDescendants,
            string expectedTitle,
            string expectedMessage,
            string expectedConfirm
        )
        {
            var invocationCount = 0;

            var confirmed = GameplayTagCatalogWindow.ConfirmDelete(hasDescendants, (title, message, confirm, cancel) =>
            {
                invocationCount++;
                Assert.That(title, Is.EqualTo(expectedTitle));
                Assert.That(message, Is.EqualTo(expectedMessage));
                Assert.That(confirm, Is.EqualTo(expectedConfirm));
                Assert.That(cancel, Is.EqualTo("Cancel"));
                return false;
            });

            Assert.That(confirmed, Is.False);
            Assert.That(invocationCount, Is.EqualTo(1));
        }

        /// <summary>Verifies an exact canonical tag reference switches to the results window instead of deleting.</summary>
        [Test]
        public void Referenced_exact_tag_blocks_delete_and_opens_reference_results()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, path);
                controller.Add("state.dead");
                var before = controller.Session!.Serialize();
                var result = GameplayTagReferenceSearchResult.Complete(
                    new[]
                    {
                        new GameplayTagReferenceMatch(
                            "state.dead",
                            "C:/Project/Assets/Actor.prefab",
                            "Assets/Actor.prefab",
                            4,
                            "state.dead"
                        ),
                    }
                );
                GameplayTagReferenceSearchResult? shown = null;
                var confirmCalls = 0;

                var deleted = window.TryDeleteSelected(
                    new GameplayTagTreeSelectionKey("game", "state.dead"),
                    result,
                    () =>
                    {
                        confirmCalls++;
                        return true;
                    },
                    displayed => shown = displayed
                );

                Assert.That(deleted, Is.False);
                Assert.That(confirmCalls, Is.Zero);
                Assert.That(shown.HasValue, Is.True);
                Assert.That(shown!.Value.Matches.Count, Is.EqualTo(1));
                Assert.That(controller.Session!.Serialize(), Is.EqualTo(before));
                Assert.That(controller.IsDirty, Is.True);
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        [TestCase(0, 0)]
        [TestCase(1, 2)]
        [TestCase(2, 1)]
        public void Unsaved_dialog_result_maps_to_the_matching_decision(int dialogResult, int expectedDecision)
        {
            Assert.That(
                (int)GameplayTagCatalogWindow.MapUnsavedChangesDialogResult(dialogResult),
                Is.EqualTo(expectedDecision)
            );
        }

        [Test]
        public void Save_decision_persists_the_real_dirty_session_before_replacement()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var controller = CreateController(path);
            controller.Add("State.Dead");

            var proceed = GameplayTagCatalogWindow.TryResolveUnsavedChanges(UnsavedChangesDecision.Save, () =>
                controller.TryExecute(controller.Save, out _)
            );

            Assert.That(proceed, Is.True);
            Assert.That(controller.IsDirty, Is.False);
            Assert.That(File.ReadAllText(path), Does.Contain("state.dead"));
        }

        [TestCase(1, true)]
        [TestCase(2, false)]
        public void Discard_proceeds_and_cancel_preserves_the_dirty_session(int decisionValue, bool expectedProceed)
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var controller = CreateController(path);
            controller.Add("State.Dead");

            var proceed = GameplayTagCatalogWindow.TryResolveUnsavedChanges((UnsavedChangesDecision)decisionValue, () =>
                controller.TryExecute(controller.Save, out _)
            );

            Assert.That(proceed, Is.EqualTo(expectedProceed));
            Assert.That(controller.IsDirty, Is.True);
            Assert.That(File.ReadAllText(path), Does.Not.Contain("state.dead"));
            Assert.That(controller.Session!.Serialize(), Does.Contain("state.dead"));
        }

        [Test]
        public void Failed_save_does_not_allow_catalog_replacement()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var controller = CreateController(path);
            controller.Add("State.Dead");
            File.Delete(path);
            Directory.CreateDirectory(path);

            var proceed = GameplayTagCatalogWindow.TryResolveUnsavedChanges(UnsavedChangesDecision.Save, () =>
                controller.TryExecute(controller.Save, out _)
            );

            Assert.That(proceed, Is.False);
            Assert.That(controller.IsDirty, Is.True);
            Assert.That(controller.Session!.Serialize(), Does.Contain("state.dead"));
        }

        [Test]
        public void Staged_readback_save_failure_preserves_destination_and_dirty_session_state()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            GameplayTagCatalogFileAdapter.CreateGameSource(path);
            var destinationBefore = File.ReadAllBytes(path);
            var controller = new GameplayTagCatalogWindowController(
                path,
                ResolveWithoutProvider,
                _ =>
                {
                },
                (destination, session) =>
                    GameplayTagCatalogFileAdapter.Save(destination, session, _ =>
                        throw new InvalidDataException("Injected staged readback failure.")
                    )
            );
            controller.Add("state.dead");
            var sessionBefore = controller.Session!.Serialize();
            var selectedSourceBefore = controller.SelectedSourceId;
            var selectedPathBefore = controller.SelectedPath;

            var succeeded = controller.TryExecute(controller.Save, out var error);

            Assert.That(succeeded, Is.False);
            Assert.That(error, Is.TypeOf<InvalidDataException>());
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(destinationBefore));
            Assert.That(controller.Session!.Serialize(), Is.EqualTo(sessionBefore));
            Assert.That(controller.SelectedSourceId, Is.EqualTo(selectedSourceBefore));
            Assert.That(controller.SelectedPath, Is.EqualTo(selectedPathBefore));
            Assert.That(controller.IsDirty, Is.True);
            Assert.That(Directory.GetFiles(_temporaryDirectory, "*.tmp"), Is.Empty);
        }

        [Test]
        public void Synchronizing_a_dirty_controller_marks_the_window_unsaved()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, path);
                controller.Add("State.Dead");
                SynchronizeUnsavedChanges(window);

                Assert.That(window.hasUnsavedChanges, Is.True);
                Assert.That(window.saveChangesMessage, Does.Contain("gameplay tag catalog"));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        [TestCase(0, true)]
        [TestCase(1, false)]
        public void Assembly_reload_resolves_the_real_dirty_session(int decisionValue, bool expectedSaved)
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, path);
                controller.Add("State.Dead");
                window.HandleBeforeAssemblyReload((UnsavedChangesDecision)decisionValue);

                Assert.That(File.ReadAllText(path).Contains("state.dead"), Is.EqualTo(expectedSaved));
                Assert.That(controller.IsDirty, Is.False);
                Assert.That(window.hasUnsavedChanges, Is.False);
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies the controller performs file and authoring work without bypassing the session.</summary>
        [Test]
        public void Controller_executes_file_and_authoring_workflow_without_bypassing_the_session()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var controller = new GameplayTagCatalogWindowController(path, ResolveWithoutProvider, _ =>
            {
            });
            Assert.That(controller.CanCreateGameSource, Is.True);
            controller.CreateGameSource();
            Assert.That(controller.CanCreateGameSource, Is.False);
            controller.Add("State.Dead", "Dead");
            controller.SetComment("State.Dead", "Knocked out");
            controller.RenameSubtree("State.Dead", "Deceased");
            Assert.That(controller.IsDirty, Is.True);
            Assert.That(controller.SelectedPath, Is.EqualTo("state.deceased"));
            controller.Save();
            Assert.That(controller.IsDirty, Is.False);
            Assert.That(File.ReadAllText(path), Does.Contain("state.deceased"));

            controller.Add("State.Stunned");
            Assert.That(controller.Reload(discardDirty: false), Is.False);
            Assert.That(controller.Session!.Serialize(), Does.Contain("state.stunned"));
            Assert.That(controller.Reload(discardDirty: true), Is.True);
            Assert.That(controller.Session!.Serialize(), Does.Not.Contain("state.stunned"));
            controller.RemoveRedirects(new[]
            {
                "state.dead"
            });
            controller.Delete("state.deceased", includeDescendants: false);
            Assert.That(controller.Session!.Serialize(), Does.Not.Contain("state.deceased"));
        }

        [Test]
        public void Controller_imports_once_into_its_fixed_path_and_never_follows_the_selected_source()
        {
            var sourcePath = Path.Combine(_temporaryDirectory, "LegacyGameplayTags.json");
            var fixedPath = Path.Combine(_temporaryDirectory, "ProjectSettings", "GameplayTags.json");
            const string original =
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"Ability.Jump\",\"comment\":\"\"}],\"redirects\":[]}";
            File.WriteAllText(sourcePath, original, new UTF8Encoding(false));
            var controller = new GameplayTagCatalogWindowController(fixedPath, ResolveWithoutProvider, _ =>
            {
            });

            controller.ImportExisting(sourcePath);
            controller.Add("ability.run");
            controller.Save();

            Assert.That(controller.GameSourcePath, Is.EqualTo(Path.GetFullPath(fixedPath)));
            Assert.That(File.ReadAllText(sourcePath), Is.EqualTo(original));
            Assert.That(File.ReadAllText(fixedPath), Does.Contain("ability.jump"));
            Assert.That(File.ReadAllText(fixedPath), Does.Contain("ability.run"));
        }

        [Test]
        public void Conflicting_import_preserves_existing_destination_and_controller_state_without_temp_residue()
        {
            var fixedPath = Path.Combine(_temporaryDirectory, "ProjectSettings", "GameplayTags.json");
            var sourcePath = WriteConflictingImportSources(fixedPath);
            var destinationBefore = File.ReadAllBytes(fixedPath);
            var sourceBefore = File.ReadAllBytes(sourcePath);
            var controller = new GameplayTagCatalogWindowController(fixedPath, ResolveWithImportConflictProvider, _ =>
            {
            });
            controller.Add("game.unsaved");
            var workspaceBefore = controller.Workspace;
            var sessionBefore = controller.Session!.Serialize();
            var selectedBefore = controller.SelectedPath;
            var dirtyBefore = controller.IsDirty;

            Assert.Throws<InvalidOperationException>(() => controller.ImportExisting(sourcePath));

            Assert.That(File.ReadAllBytes(fixedPath), Is.EqualTo(destinationBefore));
            Assert.That(File.ReadAllBytes(sourcePath), Is.EqualTo(sourceBefore));
            Assert.That(controller.Workspace, Is.SameAs(workspaceBefore));
            Assert.That(controller.Session!.Serialize(), Is.EqualTo(sessionBefore));
            Assert.That(controller.SelectedPath, Is.EqualTo(selectedBefore));
            Assert.That(controller.IsDirty, Is.EqualTo(dirtyBefore));
            Assert.That(FindImportTemporaryFiles(fixedPath), Is.Empty);
        }

        [Test]
        public void Conflicting_import_leaves_missing_destination_absent_and_source_unchanged()
        {
            var fixedPath = Path.Combine(_temporaryDirectory, "ProjectSettings", "GameplayTags.json");
            var sourcePath = WriteConflictingImportSources(destinationPath: null);
            var sourceBefore = File.ReadAllBytes(sourcePath);
            var controller = new GameplayTagCatalogWindowController(fixedPath, ResolveWithImportConflictProvider, _ =>
            {
            });
            var workspaceBefore = controller.Workspace;

            Assert.Throws<InvalidOperationException>(() => controller.ImportExisting(sourcePath));

            Assert.That(File.Exists(fixedPath), Is.False);
            Assert.That(File.ReadAllBytes(sourcePath), Is.EqualTo(sourceBefore));
            Assert.That(controller.Workspace, Is.SameAs(workspaceBefore));
            Assert.That(controller.Session, Is.Null);
            Assert.That(controller.CanCreateGameSource, Is.True);
            Assert.That(controller.IsDirty, Is.False);
            Assert.That(controller.SelectedPath, Is.Empty);
            Assert.That(FindImportTemporaryFiles(fixedPath), Is.Empty);
        }

        [Test]
        public void Controller_rename_validates_the_game_candidate_against_read_only_sources()
        {
            var fixedPath = Path.Combine(_temporaryDirectory, "ProjectSettings", "GameplayTags.json");
            Directory.CreateDirectory(Path.GetDirectoryName(fixedPath)!);
            File.WriteAllText(
                fixedPath,
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"Ability.Jump\",\"comment\":\"game\"}],"
                    + "\"redirects\":[]}",
                new UTF8Encoding(false)
            );
            WriteExternalSource("ability.jump");
            var controller = new GameplayTagCatalogWindowController(fixedPath, ResolveWithImportConflictProvider, _ =>
            {
            });

            var result = controller.RenameSubtree("game", "ABILITY.JUMP", "Leap");

            Assert.That(result.NewPath, Is.EqualTo("ability.leap"));
            Assert.That(result.ShadowedOldPaths, Is.EqualTo(new[]
            {
                "ability.jump"
            }));
            Assert.That(controller.SelectedSourceId, Is.EqualTo("game"));
            Assert.That(controller.SelectedPath, Is.EqualTo("ability.leap"));
            Assert.That(controller.Workspace.Snapshot!.Catalog.TryGet("ability.jump", out _), Is.True);
            Assert.That(controller.Workspace.Snapshot.Catalog.TryGet("ability.leap", out _), Is.True);
        }

        [Test]
        public void Controller_rejects_a_read_only_source_mutation_without_changing_state()
        {
            var fixedPath = Path.Combine(_temporaryDirectory, "ProjectSettings", "GameplayTags.json");
            Directory.CreateDirectory(Path.GetDirectoryName(fixedPath)!);
            File.WriteAllText(
                fixedPath,
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"game.keep\",\"comment\":\"\"}]," + "\"redirects\":[]}",
                new UTF8Encoding(false)
            );
            WriteExternalSource("ability.jump");
            var controller = new GameplayTagCatalogWindowController(fixedPath, ResolveWithImportConflictProvider, _ =>
            {
            });
            controller.Select("framework.external", "ABILITY.JUMP");
            var before = controller.Session!.Serialize();

            Assert.Throws<InvalidOperationException>(() =>
                controller.SetComment("framework.external", "ability.jump", "blocked")
            );

            Assert.That(controller.Session!.Serialize(), Is.EqualTo(before));
            Assert.That(controller.SelectedSourceId, Is.EqualTo("framework.external"));
            Assert.That(controller.SelectedPath, Is.EqualTo("ability.jump"));
            Assert.That(controller.IsDirty, Is.False);
        }

        /// <summary>Verifies the controller selects the full path returned by a segment rename and becomes dirty.</summary>
        [Test]
        public void Controller_selects_the_full_path_returned_by_segment_rename()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var controller = CreateController(path);
            controller.Add("State.Dead");

            controller.RenameSubtree("State.Dead", "Deceased");

            Assert.That(controller.SelectedPath, Is.EqualTo("state.deceased"));
            Assert.That(controller.IsDirty, Is.True);
        }

        [Test]
        public void Controller_case_only_rename_does_not_compile_install_or_mark_dirty()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            File.WriteAllText(
                path,
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"State.Dead\",\"comment\":\"\"}]," + "\"redirects\":[]}",
                new UTF8Encoding(false)
            );
            var controller = CreateController(path);
            var workspaceBefore = controller.Workspace;
            var sessionBefore = controller.Session;

            var result = controller.RenameSubtree("STATE.DEAD", "DEAD");

            Assert.That(result.NewPath, Is.EqualTo("state.dead"));
            Assert.That(result.ShadowedOldPaths, Is.Empty);
            Assert.That(controller.Workspace, Is.SameAs(workspaceBefore));
            Assert.That(controller.Session, Is.SameAs(sessionBefore));
            Assert.That(controller.SelectedSourceId, Is.EqualTo("game"));
            Assert.That(controller.SelectedPath, Is.EqualTo("state.dead"));
            Assert.That(controller.IsDirty, Is.False);
        }

        /// <summary>Verifies the controller updates dirty state by removed redirect count and saves the result.</summary>
        [Test]
        public void Controller_removes_redirects_marks_dirty_and_persists_the_result()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            File.WriteAllText(
                path,
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"State.Dead\",\"comment\":\"\"}],"
                    + "\"redirects\":[{\"from\":\"State.Killed\",\"to\":\"State.Dead\"}]}",
                new UTF8Encoding(false, true)
            );
            var controller = CreateController(path);
            controller.Select("State.Dead");

            Assert.That(controller.RemoveRedirects(Array.Empty<string>()), Is.Zero);
            Assert.That(controller.IsDirty, Is.False);
            Assert.That(controller.RemoveRedirects(new[]
            {
                "State.Killed"
            }), Is.EqualTo(1));
            Assert.That(controller.IsDirty, Is.True);
            Assert.That(controller.SelectedPath, Is.EqualTo("state.dead"));
            controller.Save();

            Assert.That(controller.IsDirty, Is.False);
            Assert.That(File.ReadAllText(path), Does.Not.Contain("state.killed"));
        }

        /// <summary>Verifies a failed command preserves state and produces validation diagnostics.</summary>
        [Test]
        public void Failed_command_preserves_state_and_produces_validation_diagnostics()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            File.WriteAllText(
                path,
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"State.Dead\",\"comment\":\"\"},"
                    + "{\"name\":\"State.Alive\",\"comment\":\"\"}]}",
                new UTF8Encoding(false, true)
            );
            var controller = CreateController(path);
            var before = controller.Session!.Serialize();

            var succeeded = controller.TryExecute(() => controller.RenameSubtree("State.Dead", "Alive"), out var error);

            Assert.That(succeeded, Is.False);
            Assert.That(error, Is.Not.Null);
            Assert.That(controller.Session!.Serialize(), Is.EqualTo(before));
            var diagnostic = GameplayTagValidationWindow.FormatDiagnostic(path, error!);
            Assert.That(diagnostic, Does.Contain(path));
            Assert.That(diagnostic, Does.Contain("The destination path is already active in the Game Source."));
        }

        /// <summary>Verifies a plain exception without a catalog exception shows its top-level message.</summary>
        [Test]
        public void Validation_diagnostic_preserves_generic_top_level_error_message()
        {
            var diagnostic = GameplayTagValidationWindow.FormatDiagnostic(
                "GameplayTags.json",
                new InvalidOperationException("Generic editor failure.")
            );

            Assert.That(diagnostic, Is.EqualTo("GameplayTags.json\nGeneric editor failure."));
        }

        /// <summary>Verifies a command failing after mutating the session restores the serialized and controller state.</summary>
        [Test]
        public void TryExecute_restores_a_fresh_session_after_a_partially_applied_command()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var controller = CreateController(path);
            controller.Add("State.Dead");
            controller.Save();
            var sessionBefore = controller.Session;
            var documentBefore = sessionBefore!.GameSource;
            var serializedBefore = sessionBefore.Serialize();
            var selectedPathBefore = controller.SelectedPath;
            var dirtyBefore = controller.IsDirty;

            var succeeded = controller.TryExecute(
                () =>
                {
                    controller.Add("State.Alive");
                    throw new InvalidOperationException("Command failed after mutation.");
                },
                out var error
            );

            Assert.That(succeeded, Is.False);
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
            Assert.That(controller.Session, Is.Not.SameAs(sessionBefore));
            Assert.That(controller.Session!.GameSource, Is.SameAs(documentBefore));
            Assert.That(controller.Session.Serialize(), Is.EqualTo(serializedBefore));
            Assert.That(controller.SelectedPath, Is.EqualTo(selectedPathBefore));
            Assert.That(controller.IsDirty, Is.EqualTo(dirtyBefore));
        }

        [Test]
        public void Failure_after_a_successful_save_keeps_the_saved_source_clean()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var controller = CreateController(path);
            controller.Add("State.Dead");

            var succeeded = controller.TryExecute(
                () =>
                {
                    controller.Save();
                    throw new InvalidOperationException("Development Catalog compile failed.");
                },
                out var error
            );

            Assert.That(succeeded, Is.False);
            Assert.That(error!.Message, Does.Contain("Development Catalog compile failed."));
            Assert.That(controller.IsDirty, Is.False);
            Assert.That(controller.Session!.Serialize(), Does.Contain("state.dead"));
            Assert.That(File.ReadAllText(path), Does.Contain("state.dead"));
        }

        /// <summary>Verifies the focused editor's save shortcut performs one JSON save and one local catalog build.</summary>
        [Test]
        public void Focused_save_shortcut_is_consumed_and_saves_then_builds_without_invoking_a_general_save()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            GameplayTagCatalogFileAdapter.CreateGameSource(path);
            var buildCount = 0;
            var controller = new GameplayTagCatalogWindowController(path, ResolveWithImportConflictProvider, _ =>
                buildCount++
            );
            controller.Add("State.Ready");
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                AttachController(window, controller);
                var save = new Event
                {
                    type = EventType.KeyDown,
                    keyCode = KeyCode.S,
                    control = true,
                };

                var handled = window.HandleSaveShortcut(save, isFocused: true);

                Assert.That(handled, Is.True);
                Assert.That(save.type, Is.EqualTo(EventType.Used));
                Assert.That(File.ReadAllText(path), Does.Contain("state.ready"));
                Assert.That(controller.IsDirty, Is.False);
                Assert.That(buildCount, Is.EqualTo(1));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies a post-save binary readback failure shows one real window warning and keeps the JSON and existing cache per contract.</summary>
        [Test]
        public void Save_build_failure_keeps_the_written_source_clean_and_reports_one_warning()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            GameplayTagCatalogFileAdapter.CreateGameSource(path);
            var cachePath = TagCatalogDevelopmentPath.Get("import-conflict-test", _temporaryDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var lastGoodBytes = new byte[]
            {
                31,
                41,
                59,
                26
            };
            File.WriteAllBytes(cachePath, lastGoodBytes);
            var controller = new GameplayTagCatalogWindowController(
                path,
                ResolveWithImportConflictProvider,
                workspace =>
                    GameplayTagDevelopmentCatalogBuilder.Build(workspace, _temporaryDirectory, (_, _) =>
                        throw new TagCatalogFormatException("forced local binary readback failure")
                    )
            );
            controller.Add("State.Ready");
            var warningCount = 0;
            Exception? shownError = null;
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                AttachController(window, controller);
                window.SetValidationErrorHandler(
                    (shownPath, error) =>
                    {
                        Assert.That(shownPath, Is.EqualTo(path));
                        warningCount++;
                        shownError = error;
                    }
                );
                var save = new Event
                {
                    type = EventType.KeyDown,
                    keyCode = KeyCode.S,
                    control = true,
                };

                Assert.That(window.HandleSaveShortcut(save, isFocused: true), Is.True);

                Assert.That(warningCount, Is.EqualTo(1));
                Assert.That(shownError!.Message, Does.Contain("forced local binary readback failure"));
                Assert.That(controller.IsDirty, Is.False);
                Assert.That(File.ReadAllText(path), Does.Contain("state.ready"));
                Assert.That(File.ReadAllBytes(cachePath), Is.EqualTo(lastGoodBytes));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies live refresh blocks build and editing when an external source becomes invalid while keeping unsaved game text.</summary>
        [Test]
        public void Live_source_refresh_disables_build_and_mutation_but_keeps_the_loaded_game_text()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            GameplayTagCatalogFileAdapter.CreateGameSource(path);
            WriteExternalSource("ability.jump");
            var controller = new GameplayTagCatalogWindowController(path, ResolveWithImportConflictProvider, _ =>
            {
            });
            controller.Add("state.unsaved");
            var externalPath = ImportConflictProvider.ExternalSourceMetadataPathsValue.Single();
            File.WriteAllText(externalPath, "{ malformed", new UTF8Encoding(false));

            var changed = controller.RefreshWorkspace();

            Assert.That(changed, Is.True);
            Assert.That(controller.CanBuildCatalog, Is.False);
            Assert.That(controller.CanEditGameSource, Is.False);
            Assert.That(controller.Session, Is.Not.Null);
            Assert.That(controller.Session!.Serialize(), Does.Contain("state.unsaved"));
            Assert.That(controller.IsDirty, Is.True);
            Assert.That(controller.Workspace.Diagnostics.Single(), Does.Contain("B3TAG3003"));
        }

        /// <summary>Verifies refresh and the open target update when the external source origin changes even with identical diagnostic strings.</summary>
        [Test]
        public void Live_source_refresh_replaces_equal_message_diagnostic_origin()
        {
            var gamePath = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            GameplayTagCatalogFileAdapter.CreateGameSource(gamePath);
            var externalA = Path.Combine(_temporaryDirectory, "ExternalA.json");
            var externalB = Path.Combine(_temporaryDirectory, "ExternalB.json");
            const string malformed = "{ identical malformed";
            File.WriteAllText(externalA, malformed, new UTF8Encoding(false));
            File.WriteAllText(externalB, malformed, new UTF8Encoding(false));
            ImportConflictProvider.ExternalSourceMetadataPathsValue = new[]
            {
                externalA
            };
            var controller = new GameplayTagCatalogWindowController(gamePath, ResolveWithImportConflictProvider, _ =>
            {
            });
            var messageA = controller.Workspace.Diagnostics.Single();
            Assert.That(messageA, Does.Contain("B3TAG3003"));
            Assert.That(
                controller.Workspace.DiagnosticEntries.Single().LocalSourcePath,
                Is.EqualTo(Path.GetFullPath(externalA))
            );

            ImportConflictProvider.ExternalSourceMetadataPathsValue = new[]
            {
                externalB
            };
            var workspaceB = GameplayTagEditorWorkspace.Open(ResolveWithImportConflictProvider(gamePath), gamePath);
            Assert.That(string.Equals(workspaceB.Diagnostics.Single(), messageA, StringComparison.Ordinal), Is.True);
            Assert.That(workspaceB.DiagnosticEntries.Single().LocalSourcePath, Is.EqualTo(Path.GetFullPath(externalB)));
            var changed = controller.RefreshWorkspace();
            string? openedPath = null;
            var diagnostic = controller.Workspace.DiagnosticEntries.Single();
            var opened = GameplayTagDiagnosticsPanel.OpenSource(diagnostic, path => openedPath = path);

            Assert.That(changed, Is.True);
            Assert.That(controller.Workspace.Diagnostics.Single(), Does.Contain("B3TAG3003"));
            Assert.That(opened, Is.True);
            Assert.That(openedPath, Is.EqualTo(Path.GetFullPath(externalB)));
        }

        /// <summary>Verifies validation diagnostics include the JSON path plus line and position.</summary>
        [Test]
        public void Validation_diagnostic_includes_json_path_line_and_position()
        {
            const string invalid = "{\n  \"schemaVersion\":1,\n  \"tags\":[{\"name\":\"State_Bad\"}]\n}";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(invalid));
            var error = Assert.Throws<Bun3.Gameplay.Tags.TagCatalogException>(() =>
                Bun3.Gameplay.Tags.Catalog.TagCatalogJson.Load(stream)
            );
#pragma warning restore CS0618

            var diagnostic = GameplayTagValidationWindow.FormatDiagnostic("GameplayTags.json", error!);

            Assert.That(diagnostic, Does.Contain("tags[0].name"));
            Assert.That(diagnostic, Does.Contain(error!.LineNumber.ToString()));
            Assert.That(diagnostic, Does.Contain(error.LinePosition.ToString()));
        }

        /// <summary>Verifies the tree selects the controller's newly chosen path after an authoring command.</summary>
        [Test]
        public void Reload_tree_selects_controller_path_after_add_and_rename()
        {
            var path = Path.Combine(_temporaryDirectory, "GameplayTags.json");
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, path);
                controller.Add("State.Dead");
                RefreshTree(window);
                SetTreeSelection(window, controller, "State.Dead");

                controller.Add("State.Dead.Ghost");
                RefreshTree(window);

                AssertTreeSelection(window, "state.dead.ghost");
                Assert.That(controller.SelectedPath, Is.EqualTo("state.dead.ghost"));

                controller.RenameSubtree("State.Dead", "Deceased");
                RefreshTree(window);

                AssertTreeSelection(window, "state.deceased");
                Assert.That(controller.SelectedPath, Is.EqualTo("state.deceased"));
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        /// <summary>Verifies the tree clears the lingering visual selection after the fixed game source reloads.</summary>
        [Test]
        public void Reload_tree_clears_stale_selection_after_fixed_source_reload()
        {
            var initialPath = Path.Combine(_temporaryDirectory, "InitialGameplayTags.json");
            var window = EditorWindow.GetWindow<GameplayTagCatalogWindow>();
            try
            {
                var controller = AttachController(window, initialPath);
                controller.Add("State.Dead");
                controller.Save();
                RefreshTree(window);
                SetTreeSelection(window, controller, "State.Dead");

                Assert.That(controller.Reload(discardDirty: true), Is.True);

                RefreshTree(window);

                Assert.That(GetTree(window).GetSelection(), Is.Empty);
                Assert.That(controller.SelectedPath, Is.Empty);
            }
            finally
            {
                CloseWithoutSaving(window);
            }
        }

        // Batch-mode Unity has no system clipboard and always returns an empty string; all steps
        // before the copy are verified and only this final check is skipped (a GUI session verifies it).
        private static void AssertClipboardEquals(string expected)
        {
            if (Application.isBatchMode)
            {
                Assert.Ignore("Batch mode has no system clipboard, so the copy result cannot be verified.");
            }

            Assert.That(EditorGUIUtility.systemCopyBuffer, Is.EqualTo(expected));
        }

        private static string GetPrivateString(GameplayTagCatalogWindow window, string fieldName)
        {
            var field = typeof(GameplayTagCatalogWindow).GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new InvalidOperationException("The expected Window field is missing.");
            return (string)(
                field.GetValue(window) ?? throw new InvalidOperationException("The expected Window value is missing.")
            );
        }

        private static void AssertWorkspaceState(GameplayTagEditorWorkspace actual, GameplayTagEditorWorkspace expected)
        {
            Assert.That(actual.CanCreateGameSource, Is.EqualTo(expected.CanCreateGameSource));
            Assert.That(actual.CanEditGameSource, Is.EqualTo(expected.CanEditGameSource));
            Assert.That(actual.CanBuildCatalog, Is.EqualTo(expected.CanBuildCatalog));
            Assert.That(actual.RequiresCatalogConfiguration, Is.EqualTo(expected.RequiresCatalogConfiguration));
            Assert.That(actual.Diagnostics, Is.EqualTo(expected.Diagnostics));
        }

        private static void CloseWithoutSaving(GameplayTagCatalogWindow window)
        {
            if (window.hasUnsavedChanges)
            {
                window.DiscardChanges();
            }

            window.Close();
        }

        private static void SynchronizeUnsavedChanges(GameplayTagCatalogWindow window)
        {
            var method = typeof(GameplayTagCatalogWindow).GetMethod(
                "SynchronizeUnsavedChanges",
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new InvalidOperationException("The unsaved state synchronizer is missing.");
            method.Invoke(window, null);
        }

        private static GameplayTagCatalogWindowController GetController(GameplayTagCatalogWindow window)
        {
            var field = typeof(GameplayTagCatalogWindow).GetField(
                "_controller",
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new InvalidOperationException("The catalog window controller field is missing.");
            return (GameplayTagCatalogWindowController)(
                field.GetValue(window)
                ?? throw new InvalidOperationException("The catalog window controller is missing.")
            );
        }

        private static GameplayTagCatalogWindowController AttachController(GameplayTagCatalogWindow window, string path)
        {
            var controller = CreateController(path);
            var field = typeof(GameplayTagCatalogWindow).GetField(
                "_controller",
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new InvalidOperationException("The catalog window controller field is missing.");
            field.SetValue(window, controller);
            RefreshTree(window);
            return controller;
        }

        private static void AttachController(
            GameplayTagCatalogWindow window,
            GameplayTagCatalogWindowController controller
        )
        {
            var field = typeof(GameplayTagCatalogWindow).GetField(
                "_controller",
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new InvalidOperationException("The catalog window controller field is missing.");
            field.SetValue(window, controller);
            RefreshTree(window);
        }

        private static GameplayTagCatalogWindowController CreateController(string path)
        {
            if (File.Exists(path))
            {
                GameplayTagCatalogFileAdapter.Save(path, GameplayTagCatalogEditSession.Open(File.ReadAllText(path)));
            }
            else
            {
                GameplayTagCatalogFileAdapter.CreateGameSource(path);
            }

            return new GameplayTagCatalogWindowController(path, ResolveWithoutProvider, _ =>
            {
            });
        }

        private static GameplayTagCatalogWindowController CreateControllerWithSettings(
            string path,
            Func<string?> readCatalogId,
            Func<string, string> saveCatalogId
        ) =>
            new GameplayTagCatalogWindowController(
                path,
                candidatePath =>
                    GameplayTagBuildContextResolver.ResolveDevelopment(
                        candidatePath,
                        Array.Empty<Type>(),
                        Array.Empty<string>(),
                        readCatalogId()
                    ),
                _ =>
                {
                },
                GameplayTagCatalogFileAdapter.Save,
                saveCatalogId
            );

        private static GameplayTagBuildContextResolution ResolveWithoutProvider(string path) =>
            GameplayTagBuildContextResolver.ResolveDevelopment(path, Array.Empty<Type>(), Array.Empty<string>());

        private string WriteConflictingImportSources(string? destinationPath)
        {
            var externalPath = Path.Combine(_temporaryDirectory, "ExternalTagSource.json");
            File.WriteAllText(
                externalPath,
                "{\"schemaVersion\":1,\"source\":{\"id\":\"framework.external\","
                    + "\"displayName\":\"External\",\"kind\":\"packageJson\"},"
                    + "\"tags\":[{\"name\":\"external.target\",\"comment\":\"\"}],"
                    + "\"redirects\":[{\"from\":\"legacy.path\",\"to\":\"external.target\"}]}",
                new UTF8Encoding(false)
            );
            ImportConflictProvider.ExternalSourceMetadataPathsValue = new[]
            {
                externalPath
            };

            if (destinationPath is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                File.WriteAllText(
                    destinationPath,
                    "{\"schemaVersion\":1,\"tags\":[{\"name\":\"game.keep\",\"comment\":\"\"}]," + "\"redirects\":[]}",
                    new UTF8Encoding(false)
                );
            }

            var sourcePath = Path.Combine(_temporaryDirectory, "LegacyGameplayTags.json");
            File.WriteAllText(
                sourcePath,
                "{\"schemaVersion\":1,\"tags\":[{\"name\":\"game.target\",\"comment\":\"\"}],"
                    + "\"redirects\":[{\"from\":\"legacy.path\",\"to\":\"game.target\"}]}",
                new UTF8Encoding(false)
            );
            return sourcePath;
        }

        private void WriteExternalSource(string tagPath)
        {
            var externalPath = Path.Combine(_temporaryDirectory, "ExternalTagSource.json");
            File.WriteAllText(
                externalPath,
                "{\"schemaVersion\":1,\"source\":{\"id\":\"framework.external\","
                    + "\"displayName\":\"External\",\"kind\":\"packageJson\"},"
                    + "\"tags\":[{\"name\":\""
                    + tagPath
                    + "\",\"comment\":\"package\"}],"
                    + "\"redirects\":[]}",
                new UTF8Encoding(false)
            );
            ImportConflictProvider.ExternalSourceMetadataPathsValue = new[]
            {
                externalPath
            };
        }

        private static GameplayTagBuildContextResolution ResolveWithImportConflictProvider(string path) =>
            GameplayTagBuildContextResolver.ResolveDevelopment(
                path,
                new[]
                {
                    typeof(ImportConflictProvider)
                },
                Array.Empty<string>()
            );

        private static string[] FindImportTemporaryFiles(string destinationPath)
        {
            var directory = Path.GetDirectoryName(destinationPath)!;
            return Directory.Exists(directory)
                ? Directory.GetFiles(directory, "." + Path.GetFileName(destinationPath) + ".*.tmp")
                : Array.Empty<string>();
        }

        public sealed class ImportConflictProvider : IGameplayTagBuildContextProvider
        {
            public static IReadOnlyList<string> ExternalSourceMetadataPathsValue
            {
                get;
                set;
            } = Array.Empty<string>();

            public string CatalogId => "import-conflict-test";

            public IReadOnlyList<string> ExternalSourceMetadataPaths => ExternalSourceMetadataPathsValue;

            public GameplayTagPublishedCatalogContext GetPublishedCatalog() =>
                new GameplayTagPublishedCatalogContext("published.catalog", CatalogId, "1.0.0", new byte[32]);
        }

        private static GameplayTagTreeView GetTree(GameplayTagCatalogWindow window)
        {
            var field = typeof(GameplayTagCatalogWindow).GetField(
                "_treeView",
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new InvalidOperationException("The catalog window tree field is missing.");
            return (GameplayTagTreeView)(
                field.GetValue(window) ?? throw new InvalidOperationException("The catalog window tree is missing.")
            );
        }

        private static void RefreshTree(GameplayTagCatalogWindow window)
        {
            var method = typeof(GameplayTagCatalogWindow).GetMethod(
                "ReloadTree",
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new InvalidOperationException("The catalog window reload method is missing.");
            method.Invoke(window, null);
        }

        private static void SetTreeSelection(
            GameplayTagCatalogWindow window,
            GameplayTagCatalogWindowController controller,
            string path
        )
        {
            var row = new GameplayTagTreeModel(controller.Session!)
                .Filter(string.Empty)
                .Single(candidate => string.Equals(candidate.Path, path, StringComparison.OrdinalIgnoreCase));
            GetTree(window).SetSelection(new[]
            {
                (int)row.Index
            }, TreeViewSelectionOptions.None);
            controller.Select(path);
        }

        private static void AssertTreeSelection(GameplayTagCatalogWindow window, string expectedPath)
        {
            var tree = GetTree(window);
            var selectedIds = tree.GetSelection().ToArray();
            Assert.That(selectedIds.Length, Is.EqualTo(1));
            Assert.That(tree.TryGetPath(selectedIds[0], out var actualPath), Is.True);
            Assert.That(actualPath, Is.EqualTo(expectedPath));
        }

        private static GameplayTagTreeRowModel CreateTreeRow(
            string sourceId,
            string path,
            bool isSourceRoot,
            bool isExplicit,
            bool isReadOnly,
            int id = 1,
            int parentId = 0
        ) =>
            new GameplayTagTreeRowModel(
                id,
                parentId,
                runtimeIndex: isSourceRoot ? (ushort)0 : (ushort)1,
                sourceId,
                displayName: isSourceRoot ? sourceId : string.Empty,
                path,
                comment: string.Empty,
                isSourceRoot,
                isExplicit,
                isReadOnly,
                directMatch: false
            );
    }
}
#pragma warning restore CS0618
