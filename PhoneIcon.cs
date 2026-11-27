using System;
using Il2CppInterop.Runtime;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.UI.Phone;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Couriers
{
    /// <summary>
    /// A "Couriers" icon on the phone's home screen, copied from the game's app-icon template.
    /// No Harmony hooks: the icon is added by checking for the home screen once a second, and the game scripts are
    /// stripped from the copy before it activates (a hooked phone function crashed the game in another mod).
    /// </summary>
    public static class PhoneIcon
    {
        static GameObject _icon, _holder;
        static Sprite _sprite;
        static float _nextCheck;
        static bool _closePhone;

        public static void Update()
        {
            if (_closePhone)
            {
                _closePhone = false;
                try { PersistentSingleton<Il2CppScheduleOne.GameInput>.Instance?.Exit(Il2CppScheduleOne.ExitType.Primary); } catch { }
                try { var p = PlayerSingleton<Phone>.Instance; if (p != null && p.IsOpen) p.SetIsOpen(false); } catch { }
            }
            if (_icon != null || Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 1f;
            try { Create(PlayerSingleton<HomeScreen>.Instance); }
            catch (Exception e) { Mod.Log.Warning($"Could not add phone icon (F11 still works): {e.Message}"); }
        }

        static void Create(HomeScreen hs)
        {
            if (hs == null || hs.appIconPrefab == null || hs.appIconContainer == null) return;
            if (_holder == null) { _holder = new GameObject("Couriers_IconHolder"); _holder.SetActive(false); UnityEngine.Object.DontDestroyOnLoad(_holder); }
            var icon = UnityEngine.Object.Instantiate(hs.appIconPrefab, _holder.transform);
            icon.name = "Couriers_AppIcon";
            foreach (var mb in icon.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                if ((mb.GetIl2CppType().Namespace ?? "").StartsWith("UnityEngine")) continue;
                try { UnityEngine.Object.DestroyImmediate(mb); } catch { }
            }
            icon.transform.SetParent(hs.appIconContainer, false);
            icon.SetActive(true);
            _icon = icon;

            foreach (var t in icon.GetComponentsInChildren<Text>(true))
            {
                if (t.name.IndexOf("notif", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.transform.parent != null && t.transform.parent.name.IndexOf("notif", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                t.text = "Couriers";
                break;
            }
            foreach (var tr in icon.GetComponentsInChildren<Transform>(true))
                if (tr != icon.transform && tr.name.IndexOf("notif", StringComparison.OrdinalIgnoreCase) >= 0) tr.gameObject.SetActive(false);

            Image pic = null; int best = -1;
            foreach (var img in icon.GetComponentsInChildren<Image>(true))
            {
                if (img.gameObject == icon) continue;
                int depth = 0; for (var p = img.transform; p != null && p != icon.transform; p = p.parent) depth++;
                if (depth > best) { best = depth; pic = img; }
            }
            if (pic != null) { pic.sprite = MakeSprite(); pic.color = Color.white; }

            var button = icon.GetComponent<Button>() ?? icon.GetComponentInChildren<Button>(true);
            if (button != null)
            {
                button.onClick.RemoveAllListeners();
                button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(() =>
                {
                    try { Mod.Trace("phone app tapped"); _closePhone = true; CourierWindow.OpenSoon(0.15f); }
                    catch (Exception e) { Mod.Log.Error($"Phone icon click failed: {e.Message}"); }
                })));
            }
            Mod.Log.Msg("Added Couriers app to the phone");
        }

        /// <summary>Generated icon: a teal gradient with a white van silhouette.</summary>
        static Sprite MakeSprite()
        {
            if (_sprite != null) return _sprite;
            const int S = 128;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false) { name = "Couriers_Icon" };
            var top = new Color(0.10f, 0.55f, 0.55f); var bottom = new Color(0.15f, 0.30f, 0.50f);
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    var c = Color.Lerp(bottom, top, y / (float)S);
                    float u = x / (float)S, v = y / (float)S;
                    bool body = u > 0.18f && u < 0.72f && v > 0.38f && v < 0.68f;
                    bool cab = u >= 0.72f && u < 0.86f && v > 0.38f && v < 0.58f;
                    bool wheel1 = (u - 0.32f) * (u - 0.32f) + (v - 0.36f) * (v - 0.36f) < 0.006f;
                    bool wheel2 = (u - 0.74f) * (u - 0.74f) + (v - 0.36f) * (v - 0.36f) < 0.006f;
                    if (body || cab || wheel1 || wheel2) c = Color.white;
                    tex.SetPixel(x, y, c);
                }
            tex.Apply();
            _sprite = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), 100f);
            UnityEngine.Object.DontDestroyOnLoad(tex);
            UnityEngine.Object.DontDestroyOnLoad(_sprite);
            return _sprite;
        }
    }
}
