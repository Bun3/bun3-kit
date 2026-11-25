# About Unity UI

The Unity UI package (`com.bun3.unity.ui`) provides lightweight utilities that simplify common patterns in Unity uGUI. The current focus is making `Button.interactable` state easy to manage when multiple independent conditions affect whether the button can be pressed.

# Installing Unity UI

To install this package, follow the instructions in the [Package Manager documentation](https://docs.unity3d.com/Manual/upm-ui.html).

This package has no additional setup steps. It uses the built-in `UnityEngine.UI` and `UnityEngine.EventSystems` modules, and its assembly definition references `com.bun3.unity.core` (declared as a package dependency, so the Package Manager resolves it for you).

# Using Unity UI

## ButtonInteractableScope

`ButtonInteractableScope` is a `ref struct` used inside a `using` block. It collects the results of one or more `Require(condition, ...)` calls and applies the AND-combined result to a `Button.interactable` value when the scope is disposed.

```csharp
using Bun3.Unity.UI.Buttons;

using var scope = new ButtonInteractableScope(myButton);
scope.Require(condition1, "Reason 1");
scope.Require(condition2, _handleReason2); // cached Action field
```

The button's `interactable` is set to `true` only if every `Require` received `true`. As soon as one condition fails, the button will be disabled when the scope closes.

The scope is a pure calculator meant to run every frame from `Update()`. It never presents anything itself.

### Reason selection

If several conditions fail in the same scope, the **first failure that carries a reason** wins — declaration order is priority. A failure without a reason is skipped rather than swallowing the ones after it:

```csharp
scope.Require(_isLoaded);                    // fails, no reason -> silently disabled
scope.Require(_gold >= price, "Not enough gold.");  // <- this reason is stored
scope.Require(_hasItem,       "Not enough materials."); // fails, but ignored
```

A `null` or empty `disabledMessage` is not a reason, so it does not occupy the slot either.

### Handling disabled reasons

When the scope closes with a stored `DisabledReason` (a message **or** an action, never both), it hands that reason to a `ButtonDisabledClickReceiver` on the button's GameObject — adding the component if it is not there yet, and only while the application is playing. Seeing this component in the Inspector is expected; it is an implementation detail of the scope and is not meant to be added or edited by hand.

The receiver implements `IPointerClickHandler`. `Selectable.interactable = false` makes `Button.OnPointerClick` a no-op but does not block raycasts, so the receiver still receives the click. When the disabled button is left-clicked, it calls `IButtonDisabledHandler.Handle(reason)` — for example to show a toast, open a tooltip, or invoke the captured action. Deciding between `DisabledMessage` and `DisabledAction` is the handler's responsibility.

Because reasons are replayed on click and not on dispose, re-evaluating the scope every frame costs nothing in presentation.

The receiver's gate is "the button is currently **not** interactable" (via `IsInteractable()`, so a blocking parent `CanvasGroup` counts), not "this scope disabled it". If something else disables the button, the last stored reason is still what gets replayed. This is intended, and it is safe under the package's premise: **one owner decides a given button's `interactable`, every frame.** If two owners fight over the same button, the last `Dispose()` wins and the replayed reason may not match the actual cause.

Register a global handler once at application startup:

```csharp
ButtonInteractableScope.DefaultHandler = new MyDisabledHandler();
```

Or supply a handler per scope:

```csharp
using var scope = new ButtonInteractableScope(myButton, new MyDisabledHandler());
```

If neither is set, an internal null handler is used so calls never throw.

A handler must **outlive the buttons that reference it**, because the receiver holds the reference until the click happens. Prefer an object that lives for the whole application; a short-lived `MonoBehaviour` may already be destroyed by the time the click arrives (the receiver detects a destroyed `UnityEngine.Object` handler and skips it, so the reason is dropped silently). Implementations should also be stateless, since many buttons share one `DefaultHandler`.

### API summary

| Type | Description |
|---|---|
| `ButtonInteractableScope` | `ref struct` that aggregates `Require` results, applies them to `Button.interactable` on dispose, and hands the winning reason to the button's `ButtonDisabledClickReceiver`. |
| `DisabledReason` | Payload describing why a `Require` failed: either a `DisabledMessage` string or a `DisabledAction` callback, never both. `IsEmpty` is `true` when neither is set. |
| `IButtonDisabledHandler` | Single-method strategy — `void Handle(DisabledReason reason)` — invoked when a disabled button is clicked. Only non-empty reasons are passed. |
| `ButtonDisabledClickReceiver` | `MonoBehaviour` attached automatically at runtime. Stores the reason and replays it on left-click while the button is not interactable. |

### Method overloads

| Method | Behavior |
|---|---|
| `Require(bool condition, string disabledMessage = null)` | If `condition` is `false`, stores a `DisabledReason` with the given message. A `null` or empty message stores nothing, so the button is disabled silently. |
| `Require(bool condition, Action disabledAction)` | If `condition` is `false` and `disabledAction` is not `null`, stores a `DisabledReason` carrying the action. |

Either overload only stores a reason if no earlier `Require` in the same scope already claimed the slot.

### Allocation

Arguments are evaluated before `Require` is entered, so the scope cannot prevent allocations at the call site. In a per-frame `Update()`:

- Pass a cached `Action` field, not a method group or lambda — `Require(cond, OpenPopup)` and `Require(cond, () => OpenPopup())` allocate a delegate every frame. Assign `_openPopup = OpenPopup;` once in `Awake()`.
- Prefer constant strings — `Require(gold >= price, $"Need {price - gold} more gold")` allocates a string every frame. Build interpolated messages only when the value changes, and cache them.

## Popup stack

`Bun3.Unity.UI.Popups` provides a domain-agnostic popup/modal stack: push/pop with layer ordering, duplicate policies, a sequential display queue, back-key routing, and animation await points. Everything game-specific — prefab loading, parenting, dim/sound presentation — is injected through delegates and virtual methods.

```csharp
using Bun3.Unity.UI.Popups;

// 1. Derive popups from Popup (override animation/back hooks as needed).
//    Popup, ToastView, LoadingView all share the UIView base: PlayShowAsync/PlayHideAsync
//    transition hooks + built-in scale/fade animation flags (inspector) as the default.
public sealed class ShopPopup : Popup
{
    protected override UniTask PlayShowAsync(CancellationToken ct) => _tween.PlayAsync(ct);
    protected override bool OnBackRequested() => !_isPurchasing; // refuse close mid-purchase
}

// 2. Create one stack, supplying how popups are created and released.
_stack = new PopupStack(
    factory: (key, ct) => LoadAndInstantiateAsync(key, ct), // Resources/Addressables/pool — your call
    releaser: popup => Destroy(popup.gameObject));           // omit for default Destroy

// 3. Drive it. The popup TYPE is the key (legacy ShowPopup<T> style) — the class name
//    becomes the load address your factory receives. A string name is only for
//    (a) prefab variants of the same class and (b) data-driven opens.
_stack.Push<ShopPopup>();                              // fire-and-forget
var shop = await _stack.PushAsync<ShopPopup>();        // await open animation, get the TYPED instance
_stack.Push<ShopPopup>("ShopPopup_Halloween");         // same class, different prefab = distinct popup
_stack.Push("ShopPopup");                              // data-driven (server/table string) — same key
_stack.Push<SystemAlertPopup>(layer: 100);             // higher layer stays on top
_stack.Push<ShopPopup>(duplicate: PopupDuplicatePolicy.Replace);
_stack.Enqueue<LevelUpPopup>();                        // shows when the stack is empty, one at a time
_stack.HandleBack();                                   // route ESC/Android back to the top popup

// 4. Pass initial data without synchronous instantiation: implement IPopupArg<TArg>
//    and it arrives right after the async load, before the open animation.
_stack.PushWithArg<ItemDetailPopup, ItemDetailArgs>(new ItemDetailArgs(itemId));
_stack.EnqueueWithArg("RewardPopup", rewardArgs);      // string-key form for data-driven paths

// A popup may implement IPopupArg<TArg> for several TArg types to expose multiple
// initialization routes — e.g. a typed code path plus a designer-data string path.
// The static type at the call site picks which OnPopupArg runs.
public sealed class ItemDetailPopup : Popup, IPopupArg<int>, IPopupArg<string>
{
    public void OnPopupArg(int defId)     { /* from code */ }
    public void OnPopupArg(string token)  => OnPopupArg(int.Parse(token)); // from table/server data
}
// To make the string route mandatory for every popup (like an abstract token method),
// enforce it in your game's base class: abstract class GamePopup : Popup, IPopupArg<string>.

// 5. Reuse an already-open instance instead of stacking a duplicate (legacy GetOrShowPopup):
//    moves it to the top of its layer and re-delivers the arg via IPopupArg.
var shop = await _stack.PushWithArgAsync<ShopPopup, ShopArgs>(shopArgs,
    duplicate: PopupDuplicatePolicy.Focus);

// 6. Channel queue: show one at a time *within this queue* — on top of other popups.
//    (PopupStack.Enqueue waits for an empty stack; PopupQueue only waits for its own popup.)
//    Higher priority shows first; FIFO within the same priority.
_rewardQueue = new PopupQueue(_stack);
_rewardQueue.EnqueueWithArg<PromotionPopup, RankArgs>(rankArgs, priority: 2);
_rewardQueue.EnqueueWithArg<GotItemsPopup, ItemArgs>(itemArgs);       // priority 0

// 7. Pooling + preload: plug the pool straight into the stack.
_pool = new PopupPool(LoadPopupAsync);
_stack = new PopupStack(_pool.RentAsync, _pool.Return);
await _pool.PreloadAsync<ShopPopup>();         // marks the key pooled + stocks an instance

// 8. Sibling ordering: optional arranger keeps sibling indices matching stack order
//    (assumes a popup-only parent). Order notifications and dim handling live in the
//    stack itself, so this is purely about transform order.
_arranger = new PopupSiblingArranger(_stack);

// 8b. Dim: assign the popup prefab's dim object to the serialized BackgroundDim field
//     (leave null for dimless popups). The stack keeps exactly one dim visible — the
//     topmost popup that HAS a dim — so a dimless popup on top keeps the dim below it.

// 8c. Or wire everything at once and let Dispose() tear it down in order:
_popups = new PopupManagerBuilder(LoadPopupAsync)
    .UsePool()                                  // wraps the loader in a PopupPool
    .UseBackKey(gameObject, ShowQuitDialog)     // attaches PopupBackKeyRouter, injects the stack
    .UseSiblingArranger()
    .Build();
_popups.Stack.Push<ShopPopup>();

// 8d. Global access (legacy GameManager.Get().ShowPopup style): assign the built manager
//     to the optional static slot in your bootstrap. Dispose() clears it automatically.
//     The manager mirrors the common stack verbs, so no .Stack hop is needed day to day.
PopupManager.Instance = _popups;
PopupManager.Instance.Push<ShopPopup>();                          // from anywhere
PopupManager.Instance.PushWithArg<ItemDetailPopup, ItemDetailArgs>(args);
PopupManager.Instance.Enqueue("RewardPopup");

// 8e. Result popups (legacy Callback(int result)): derive from Popup<TResult>, call
//     SetResult before closing. Closing without SetResult (back key, cancel) yields
//     defaultResult — cancel needs no extra code.
public sealed class ConfirmPopup : Popup<bool>, IPopupArg<string>
{
    public void OnPopupArg(string message) { /* bind label */ }
    void OnYes() { SetResult(true); Close(); }
    void OnNo()  => Close();
}
// The where TPopup : Popup<TResult> constraint checks the popup↔result pairing at
// COMPILE time — no key declarations needed at all:
bool ok    = await _stack.PushForResultAsync<ConfirmPopup, string, bool>("Delete this?");
var picked = await _stack.PushForResultAsync<ItemPickPopup, ItemInstance>(); // null = cancelled
// (string-key overloads remain for data-driven opens; those are checked at runtime.)

// 9. Input protection (all serialized flags on Popup, on by default where safe):
//    - raycasts are blocked during open/close transitions (+optional post-open delay);
//      a transition that completes within the same call leaves the CanvasGroup untouched
//    - EventSystem selection is cleared on open
//    - closeOnDimClick: clicking the dim closes the popup (respects close scopes)
//    Built-in scale-pop/fade animations (legacy animated/faded/animDuration) run from the
//    default PlayOpen/CloseAsync — overriding those hooks replaces them.
//    OnBecameTopmost()/OnCovered() fire as popups stack over each other.

// 9b. Whole-stack signals and bulk close:
_stack.CloseAll(except: settingsPopup);        // normal close path (animations run) — Clear() skips them
_stack.CloseAll(p => p.Layer == 0);
await _stack.WaitUntilEmptyAsync();            // auto-landing/tutorial gate (legacy UISequence)
_stack.Emptied += TryStartAutoLanding;

// 9c. Universal alert (legacy Popup_Alert): keep fluent setters ON YOUR popup class —
//     open-ended, any content can extend it with more setters — and pass the chain as a
//     `configure` callback. It runs after the async load, before the open animation, so
//     the legacy builder DX survives without synchronous instantiation.
public sealed class AlertPopup : Popup<bool>
{
    public AlertPopup SetTitle(string t) { ...; return this; }
    public AlertPopup SetDesc(string d)  { ...; return this; }
    public AlertPopup SetItems(IEnumerable<AddItem> items) { ...; return this; } // game extension
    void OnOk() { SetResult(true); Close(); }
    // reset widgets to defaults in OnAttached() — legacy Initialize(), pool-reuse safe
}
bool ok = await _stack.PushForResultAsync<AlertPopup, bool>(
    p => p.SetTitle("Title").SetDesc("Body").SetItems(rewards));
// Focus re-applies the chain to the live instance (legacy GetOrShow().Set...);
// Queue keeps the chain until the popup is actually shown.

// 9d. Toasts (Bun3.Unity.UI.Toasts) — independent of the popup stack, one at a time:
_toasts = new ToastQueue<string>(CreateToastViewAsync, defaultDuration: 2f, capacity: 10,
    duplicateComparer: StringComparer.Ordinal);
_toasts.Show("Item acquired");
_toasts.Show("Server error", force: true);     // jumps the queue, skips the current toast

// 9e. Loading overlay (Bun3.Unity.UI.Loading) — ref-counted, flash-free (delayed show):
_loading = new LoadingOverlay(CreateLoadingViewAsync, showDelay: 0.2f);
using (_loading.Begin()) await SendPacketAsync(req, ct);
var data = await _loading.During(FetchAsync(ct));
_loading.SetProgress(0.7f);

// 10. Block closing while the popup is busy (ref-counted; nested locks compose).
//    A Close/back during the lock is *deferred*, not lost — it runs when the last lock lifts.
using (BlockClose())                                   // sequence direction, cutscenes
    await PlaySequenceAsync(ct);
var res = await BlockCloseWhile(SendPacketAsync(req, ct)); // server round-trip
```

Behavior rules:

- The stack is ordered by (layer ascending, push order); `Top` is the end. Back-key routing, `Pop()`, and `HandleBack()` always target the top.
- `PopupDuplicatePolicy` decides what happens when the same `PopupKey` is already open or loading: `Ignore` (default), `Queue` (append to the sequential queue), or `Replace` (close the existing instance, open a new one).
- `Enqueue` items display one at a time, each waiting until the stack is completely empty — the pattern for reward chains. `popup.WaitUntilClosedAsync()` awaits an individual popup's dismissal.
- `HandleBack()` consumes the key whenever any popup is present. A top popup in transition swallows the input; `OnBackRequested()` returning `false` refuses the close. Only an empty stack returns `false`, letting the game show its own quit dialog. Attach the optional `PopupBackKeyRouter` component (assign its `Stack`) to poll ESC/Android back automatically under both input backends.
- `Clear()` skips animations, cancels in-flight loads, ignores close locks, and releases everything — for scene transitions.
- While `IsCloseBlocked` (any `BlockClose`/`BlockCloseWhile` lock held), back keys are consumed without routing and `Close` requests are deferred until the last lock releases. Hook `OnCloseBlockedChanged(bool)` to drive raycast blocking or spinners.
- The push/pop/back paths allocate no closures, LINQ, or strings. (`*WithArg` uses generics — no boxing on the direct path; only queued args allocate a small holder, and that queue is a cold path.)

## VirtualList

`VirtualList` shows a vertical list whose items have different heights, creating cells only for visible items. Text is never clipped: each cell's preferred height becomes its row height.

### Layout contract

- Put `VirtualList` on the `ScrollRect` GameObject. The viewport is `ScrollRect.viewport`, or the `ScrollRect` itself.
- The list forces the content and every cell to top-stretch anchors with pivot (0.5, 1) and sets their heights. Do not add a LayoutGroup or ContentSizeFitter to the content, or a ContentSizeFitter to cells.
- Each cell root must report a preferred height, for example a `VerticalLayoutGroup` with *Control Child Size → Height*, or a `LayoutElement`.
- `IVirtualListSource.Count` must change only together with a notification. A source backed by a ring buffer (where one add evicts the oldest item) should expose a displayed count and update it between `NotifyRemovedFromStart` and `NotifyAppended`.

### Measurement and estimates

- An item is measured once, the first time it becomes visible: the list sets the cell width, calls `BindCell`, rebuilds the cell layout, and reads its preferred height.
- `SetSource`, `Refresh` and width changes mark every item unmeasured; only visible items are measured again.
- Unmeasured items use `IVirtualListEstimator.EstimateHeight` when the source implements it, otherwise `EstimatedItemHeight`. The estimator runs for every item on a refresh, so keep it to arithmetic on your data. Overestimating keeps the view steadier.

### Reading position

Notifications (`NotifyAppended`, `NotifyRemovedFromStart`) and refreshes record an anchor first: the end when `IsAtEnd`, otherwise the topmost measured visible item and its offset. After the change the anchor is restored, so appending or removing from the start never moves what you are reading. Scrolling is different: it anchors on the topmost measured visible item, never the end, and moves the view only after measuring revealed items changed heights, so scrolling up inside `EndThreshold` does not snap back. While the user drags, the list rebases the `ScrollRect` drag origin after moving the content.

### Limits

- Vertical only; append at the end and remove from the start only.
- The scrollbar size and position are approximate while estimates remain, and drift slightly as items are measured.
- Calls made while the list is inactive are applied on the first `LateUpdate` after activation.

# Technical details

## Requirements

- Unity 6000.3
- `UnityEngine.UI` and `UnityEngine.EventSystems` (built-in)
- `com.bun3.unity.core` 0.5.0
- `com.cysharp.unitask` (popup lifecycle awaits)

## Package contents

| Location | Description |
|---|---|
| `Runtime/Buttons/` | `ButtonInteractableScope`, `DisabledReason`, `IButtonDisabledHandler`, and `ButtonDisabledClickReceiver` source. |
| `Runtime/Popups/` | One flat folder = one namespace (`Bun3.Unity.UI.Popups`). `Popup`(+`Popup<TResult>` in the same file, +`.CloseScope` partial), `PopupStack` partials (`.Push`/`.Close`/`.Result`/`.Queue`), `PopupKey`, `PopupPhase`, `PopupDuplicatePolicy`, `IPopupArg<TArg>`, `PopupCloseScope`, `PopupQueue`, `PopupPool`, `PopupSiblingArranger`, `PopupBackKeyRouter`, `PopupManager`(+`.Facade`), `PopupManagerBuilder`, delegates. |
| `Runtime/Toasts/` | `ToastQueue<TData>`, `ToastView<TData>` — sequential toast display independent of the popup stack. |
| `Runtime/Loading/` | `LoadingOverlay`(+`LoadingScope`), `LoadingView` — ref-counted, flash-free loading indicator. |
| `Runtime/Lists/` | `VirtualList`, `VirtualListLayout` (internal), `IVirtualListSource`, `IVirtualListEstimator` — variable-height virtualized list. |
| `Samples/ButtonInteractableScope/` | Sample MonoBehaviour and handler demonstrating typical usage. |
| `Tests/Runtime/` | PlayMode tests (`Bun3.Unity.UI.Tests`). |
| `Tests/Editor/` | EditMode tests (`Bun3.Unity.UI.Editor.Tests`), covering the popup stack. |

## Document revision history

| Date | Reason |
|---|---|
| 2026-10-12 | Added `VirtualList`. Matches package version 0.4.0. |
| 2026-08-17 | Added the popup/modal stack (`Bun3.Unity.UI.Popups`). |
| 2026-07-26 | Reworked for click-time reason replay. Matches package version 0.2.0. |
| 2026-05-08 | Document created. Matches package version 0.1.0. |
