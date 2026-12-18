#nullable enable
using System;
using System.Collections.Generic;
using Bun3.Unity.Core.Utils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Bun3.Unity.UI.Lists
{
    /// <summary>
    /// Vertical virtualized list with variable item heights for a <see cref="ScrollRect"/> on the same GameObject.
    /// Only visible items get cells. An item is measured from its cell's preferred height the first time it
    /// becomes visible; unmeasured items use estimates. Appends, removals from the start, measurement and width
    /// changes keep the reading position, and new items are followed only while <see cref="IsAtEnd"/>.
    /// </summary>
    /// <remarks>
    /// Layout contract: the list forces the content and every cell to top-stretch anchors with pivot (0.5, 1) and
    /// sets their heights. Do not put a LayoutGroup or ContentSizeFitter on the content, or a ContentSizeFitter on
    /// cells; each cell root must report a preferred height (for example a VerticalLayoutGroup that controls child
    /// height, or a LayoutElement). Calls made while the list is inactive are applied on its first LateUpdate after
    /// activation. The scrollbar is approximate while estimates remain.
    /// </remarks>
    [RequireComponent(typeof(ScrollRect))]
    [DisallowMultipleComponent]
    public sealed class VirtualList : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        enum AnchorKind : byte
        {
            Top,
            End,
            Item,
        }

        readonly struct Anchor
        {
            public static readonly Anchor Top = new Anchor(AnchorKind.Top, 0, 0);
            public static readonly Anchor End = new Anchor(AnchorKind.End, 0, 0);
            public readonly AnchorKind Kind;
            public readonly int Index;
            public readonly float Offset;

            public Anchor(AnchorKind kind, int index, float offset)
            {
                Kind = kind;
                Index = index;
                Offset = offset;
            }

            public Anchor AfterRemoving(int count) =>
                Kind != AnchorKind.Item ? this
                : Index >= count ? new Anchor(Kind, Index - count, Offset)
                : new Anchor(Kind, 0, 0);
        }

        const int MaxSettlePasses = 64;

        [SerializeField]
        RectOffset padding = new RectOffset();

        [SerializeField, Min(0)]
        float spacing;

        [SerializeField, Min(1)]
        float estimatedItemHeight = 40;

        [SerializeField, Min(0)]
        float endThreshold = 1;

        readonly VirtualListLayout _layout = new VirtualListLayout(0);
        readonly List<RectTransform> _cells = new List<RectTransform>();
        readonly Stack<RectTransform> _pool = new Stack<RectTransform>();
        ScrollRect? _scroll;
        IVirtualListSource? _source;
        IVirtualListEstimator? _estimator;
        PointerEventData? _drag;
        int _first;
        float _cellWidth = -1;
        bool _refreshPending;
        bool _topPending;
        bool _endPending;
        bool _settling;

        /// <summary>Space around the items inside the content. Assigning refreshes the list.</summary>
        public RectOffset Padding
        {
            get => padding;
            set
            {
                padding = value ?? throw new ArgumentNullException(nameof(value));
                Refresh();
            }
        }

        /// <summary>Vertical gap between items. Assigning refreshes the list.</summary>
        public float Spacing
        {
            get => spacing;
            set
            {
                spacing = Mathf.Max(0, value);
                Refresh();
            }
        }

        /// <summary>Height of unmeasured items when the source is not an <see cref="IVirtualListEstimator"/>. Must be positive.</summary>
        public float EstimatedItemHeight
        {
            get => estimatedItemHeight;
            set => estimatedItemHeight = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        /// <summary>How far above the bottom, in pixels, still counts as the end. Must not be negative.</summary>
        public float EndThreshold
        {
            get => endThreshold;
            set => endThreshold = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        /// <summary>True within <see cref="EndThreshold"/> of the bottom, or when the content is shorter than the viewport.</summary>
        public bool IsAtEnd => ScrollTop >= MaxScroll - endThreshold;

        ScrollRect Scroll => _scroll != null ? _scroll : _scroll = GetComponent<ScrollRect>();

        RectTransform Viewport => Scroll.viewport != null ? Scroll.viewport : (RectTransform)transform;

        RectTransform Content =>
            Scroll.content != null
                ? Scroll.content
                : throw new InvalidOperationException("VirtualList requires ScrollRect.content.");

        float ViewportHeight => Viewport.rect.height;

        float CurrentWidth => Mathf.Max(0, Viewport.rect.width - padding.horizontal);

        float TotalHeight => padding.vertical + _layout.ContentHeight;

        float MaxScroll => Mathf.Max(0, TotalHeight - ViewportHeight);

        int SourceCount => _source?.Count ?? 0;

        float ScrollTop
        {
            get => Content.anchoredPosition.y;
            set => Content.anchoredPosition = new Vector2(Content.anchoredPosition.x, value);
        }

        /// <summary>Shows <paramref name="value"/> from the top, with every item unmeasured. Cells from a different source are destroyed.</summary>
        public void SetSource(IVirtualListSource? value)
        {
            if (!ReferenceEquals(value, _source))
            {
                DestroyCells();
            }

            _source = value;
            _estimator = value as IVirtualListEstimator;
            _topPending = true;
            Refresh();
        }

        /// <summary>Marks every item unmeasured and rebuilds from <see cref="IVirtualListSource.Count"/>, keeping the reading position.</summary>
        public void Refresh()
        {
            if (!isActiveAndEnabled)
            {
                _refreshPending = true;
                return;
            }

            var anchor = _topPending ? Anchor.Top : Capture();
            _refreshPending = _topPending = false;
            Rebuild(anchor);
            if (!_endPending)
            {
                return;
            }

            _endPending = false;
            Scroll.StopMovement();
            Settle(Anchor.End);
        }

        /// <summary>Reports <paramref name="count"/> items added at the end of the source.</summary>
        /// <exception cref="InvalidOperationException">The source count does not match while the list is active.</exception>
        public void NotifyAppended(int count)
        {
            if (count < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            if (count == 0 || Absorb())
            {
                return;
            }

            if (SourceCount != _layout.Count + count)
            {
                throw new InvalidOperationException("The source count does not match the appended count.");
            }

            var anchor = Capture();
            for (int i = 0; i < count; i++)
            {
                _layout.Append(Estimate(_layout.Count));
            }

            Settle(anchor);
        }

        /// <summary>Reports <paramref name="count"/> items removed from the start of the source.</summary>
        /// <exception cref="InvalidOperationException">The source count does not match while the list is active.</exception>
        public void NotifyRemovedFromStart(int count)
        {
            if (count < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            if (count == 0 || Absorb())
            {
                return;
            }

            if (count > _layout.Count || SourceCount != _layout.Count - count)
            {
                throw new InvalidOperationException("The source count does not match the removed count.");
            }

            var anchor = Capture();
            ReleaseCells();
            _layout.RemoveFromStart(count);
            Settle(anchor.AfterRemoving(count));
        }

        /// <summary>Stops inertia and jumps to the bottom.</summary>
        public void ScrollToEnd()
        {
            if (Absorb())
            {
                _endPending = true;
                return;
            }

            Scroll.StopMovement();
            Settle(Anchor.End);
        }

        /// <inheritdoc />
        public void OnBeginDrag(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left)
            {
                _drag = eventData;
            }
        }

        /// <inheritdoc />
        public void OnDrag(PointerEventData eventData)
        {
            if (_drag != null)
            {
                _drag = eventData;
            }
        }

        /// <inheritdoc />
        public void OnEndDrag(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left)
            {
                _drag = null;
            }
        }

        void Awake()
        {
            Scroll.horizontal = false;
            Scroll.vertical = true;
            Scroll.onValueChanged.AddListener(OnScrolled);
        }

        void OnDestroy()
        {
            if (_scroll != null)
            {
                _scroll.onValueChanged.RemoveListener(OnScrolled);
            }
        }

        void OnDisable() => _drag = null;

        void LateUpdate()
        {
            if (_refreshPending)
            {
                Refresh();
            }
            else if (_source != null && Mathf.Abs(CurrentWidth - _cellWidth) > 0.5f)
            {
                Refresh();
            }
        }

        void OnScrolled(Vector2 _)
        {
            if (_settling || _refreshPending || _source == null || !isActiveAndEnabled)
            {
                return;
            }

            // No end anchor here: scrolling up inside EndThreshold must not snap back when a revealed item is measured.
            Settle(Capture(allowEnd: false), restore: false);
        }

        // Deferred calls are applied by the next Refresh, which restarts from source.Count.
        bool Absorb()
        {
            if (_refreshPending)
            {
                return true;
            }

            if (isActiveAndEnabled)
            {
                return false;
            }

            _refreshPending = true;
            return true;
        }

        void Rebuild(Anchor anchor)
        {
            ReleaseCells();
            var content = Content;
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = new Vector2(1, 1);
            content.pivot = new Vector2(0.5f, 1);
            content.sizeDelta = new Vector2(0, content.sizeDelta.y);
            _cellWidth = CurrentWidth;
            _layout.Clear();
            _layout.Spacing = spacing;
            int count = SourceCount;
            for (int i = 0; i < count; i++)
            {
                _layout.Append(Estimate(i));
            }

            Settle(anchor);
        }

        float Estimate(int index)
        {
            if (_estimator == null)
            {
                return estimatedItemHeight;
            }

            float height = _estimator.EstimateHeight(index, _cellWidth);
            return height > 0 && !float.IsInfinity(height) ? height : estimatedItemHeight;
        }

        Anchor Capture(bool allowEnd = true)
        {
            if (_layout.Count == 0 || allowEnd && IsAtEnd)
            {
                return Anchor.End;
            }

            float top = ScrollTop - padding.top;
            int a = _layout.IndexAt(top);
            int b = _layout.IndexAt(top + ViewportHeight);
            int index = a;
            for (int i = a; i <= b; i++)
            {
                if (!_layout.IsMeasured(i))
                {
                    continue;
                }

                index = i;
                break;
            }

            return new Anchor(AnchorKind.Item, index, top - _layout.GetTop(index));
        }

        float Restore(in Anchor anchor)
        {
            float target = anchor.Kind switch
            {
                AnchorKind.Top => 0,
                AnchorKind.End => MaxScroll,
                _ => anchor.Index >= _layout.Count
                    ? MaxScroll
                    : padding.top + _layout.GetTop(anchor.Index) + anchor.Offset,
            };
            return Mathf.Clamp(target, 0, MaxScroll);
        }

        // A scroll-driven settle restores only after a measurement changed heights, so elastic overscroll survives.
        void Settle(Anchor anchor, bool restore = true)
        {
            if (_settling)
            {
                return;
            }

            _settling = true;
            try
            {
                for (int pass = 0; pass < MaxSettlePasses; pass++)
                {
                    Content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, TotalHeight);
                    if (restore)
                    {
                        ScrollTop = Restore(anchor);
                    }

                    if (!SyncCells())
                    {
                        break;
                    }

                    restore = true;
                }

                PlaceCells();
                if (!restore)
                {
                    return;
                }

                if (_drag != null)
                {
                    Scroll.OnBeginDrag(_drag);
                }

                Scroll.Rebuild(CanvasUpdate.PostLayout);
            }
            finally
            {
                _settling = false;
            }
        }

        // Returns true when a newly visible item was measured at a height different from its estimate.
        bool SyncCells()
        {
            if (_layout.Count == 0)
            {
                ReleaseCells();
                return false;
            }

            float top = ScrollTop - padding.top;
            int a = _layout.IndexAt(top);
            int b = _layout.IndexAt(top + ViewportHeight);
            while (_cells.Count > 0 && _first < a)
            {
                Release(_cells[0]);
                _cells.RemoveAt(0);
                _first++;
            }

            while (_cells.Count > 0 && _first + _cells.Count - 1 > b)
            {
                Release(_cells[_cells.Count - 1]);
                _cells.RemoveAt(_cells.Count - 1);
            }

            if (_cells.Count == 0)
            {
                _first = a;
            }

            bool changed = false;
            while (_first > a)
            {
                _first--;
                _cells.Insert(0, Show(_first, ref changed));
            }

            while (_first + _cells.Count - 1 < b)
            {
                _cells.Add(Show(_first + _cells.Count, ref changed));
            }

            return changed;
        }

        RectTransform Show(int index, ref bool changed)
        {
            var cell = _pool.Count > 0 ? _pool.Pop() : CreateCell();
            cell.gameObject.SetActive(true);
            cell.anchorMin = new Vector2(0, 1);
            cell.anchorMax = new Vector2(1, 1);
            cell.pivot = new Vector2(0.5f, 1);
            cell.sizeDelta = new Vector2(-padding.horizontal, cell.sizeDelta.y);
            cell.anchoredPosition = new Vector2((padding.left - padding.right) * 0.5f, cell.anchoredPosition.y);
            _source!.BindCell(cell, index);
            if (!_layout.IsMeasured(index))
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(cell);
                float height = LayoutUtility.GetPreferredHeight(cell);
                if (Mathf.Abs(height - _layout.GetHeight(index)) > 0.01f)
                {
                    changed = true;
                }

                _layout.SetMeasured(index, height);
            }

            return cell;
        }

        RectTransform CreateCell()
        {
            var cell = _source!.CreateCell(Content);
            if (cell == null)
            {
                throw new InvalidOperationException("IVirtualListSource.CreateCell returned null.");
            }

            cell.SetParent(Content, false);
            return cell;
        }

        void PlaceCells()
        {
            for (int k = 0; k < _cells.Count; k++)
            {
                int index = _first + k;
                var cell = _cells[k];
                cell.anchoredPosition = new Vector2(cell.anchoredPosition.x, -(padding.top + _layout.GetTop(index)));
                cell.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, _layout.GetHeight(index));
            }
        }

        void Release(RectTransform cell)
        {
            cell.gameObject.SetActive(false);
            _pool.Push(cell);
        }

        void ReleaseCells()
        {
            for (int i = 0; i < _cells.Count; i++)
            {
                Release(_cells[i]);
            }

            _cells.Clear();
            _first = 0;
        }

        void DestroyCells()
        {
            ReleaseCells();
            while (_pool.Count > 0)
            {
                var cell = _pool.Pop();
                if (cell != null)
                {
                    cell.gameObject.SafeDestroy();
                }
            }
        }
    }
}
