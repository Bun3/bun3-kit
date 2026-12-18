using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Bun3.Unity.Telemetry
{
    /// <summary>Records clicks, submits and values of one control as Ui records. Input text is never recorded, only its length.</summary>
    sealed class UiControlTracker : MonoBehaviour, IPointerClickHandler, ISubmitHandler, IPointerUpHandler
    {
        static ClickBurst Burst = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetBurst() => Burst = new ClickBurst();

        Selectable _selectable;
        TMP_Dropdown _dropdown;
        TMP_InputField _input;
        Slider _slider;
        Toggle _toggle;
        string _path;

        string Path => _path ??= UiPath.Of(transform);

        void Awake()
        {
            _selectable = GetComponent<Selectable>();
            _dropdown = _selectable as TMP_Dropdown;
            _input = _selectable as TMP_InputField;
            _slider = _selectable as Slider;
            _toggle = _selectable as Toggle;
            if (_dropdown != null)
            {
                _dropdown.onValueChanged.AddListener(OnDropdown);
            }

            if (_input != null)
            {
                _input.onSubmit.AddListener(OnSubmitText);
            }
        }

        void OnDestroy()
        {
            if (_dropdown != null)
            {
                _dropdown.onValueChanged.RemoveListener(OnDropdown);
            }

            if (_input != null)
            {
                _input.onSubmit.RemoveListener(OnSubmitText);
            }
        }

        internal static void TickBurst(double now)
        {
            if (Burst.Tick(now, out var p, out var n))
            {
                EmitRepeat(p, n);
            }
        }

        static void EmitRepeat(string p, int n) =>
            Telemetry.Track(TelemetryCategory.Ui, "ui_click_repeat", ("path", p), ("count", n));

        public void OnPointerClick(PointerEventData e)
        {
            if (_selectable == null || _slider != null)
            {
                return; // Sliders are recorded on release only
            }

            if (!Burst.Register(Path, Time.realtimeSinceStartupAsDouble, out var ended, out var n))
            {
                return;
            }

            if (ended != null)
            {
                EmitRepeat(ended, n);
            }

            var kind =
                _selectable is Button ? "button"
                : _toggle != null ? "toggle"
                : _input != null ? "input"
                : _dropdown != null ? "dropdown"
                : "other";
            if (_toggle != null)
            {
                Telemetry.Track(
                    TelemetryCategory.Ui,
                    "ui_click",
                    ("kind", kind),
                    ("path", Path),
                    ("interactable", _selectable.interactable),
                    ("value", _toggle.isOn)
                );
            }
            else
            {
                Telemetry.Track(
                    TelemetryCategory.Ui,
                    "ui_click",
                    ("kind", kind),
                    ("path", Path),
                    ("interactable", _selectable.interactable)
                );
            }
        }

        public void OnSubmit(BaseEventData e)
        {
            // A keyboard submit is the same action as a click. Input fields record through onSubmit.
            if (_selectable is Button || _toggle != null)
            {
                OnPointerClick(null);
            }
        }

        public void OnPointerUp(PointerEventData e)
        {
            if (_slider != null)
            {
                Telemetry.Track(TelemetryCategory.Ui, "ui_slider", ("path", Path), ("value", _slider.value));
            }
        }

        void OnDropdown(int index) =>
            Telemetry.Track(TelemetryCategory.Ui, "ui_dropdown", ("path", Path), ("index", index));

        void OnSubmitText(string text) =>
            Telemetry.Track(TelemetryCategory.Ui, "ui_input_submit", ("path", Path), ("length", text?.Length ?? 0));
    }
}
