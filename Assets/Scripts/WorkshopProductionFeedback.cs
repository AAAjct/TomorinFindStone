using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;
using UnityEngine.UI;

namespace Tomorin
{
    public sealed partial class WorkshopApp
    {
        private const int MaxIncomeLabels = 32;
        private const float IncomeCadence = .4f;
        private sealed class IncomeLabel
        {
            internal Text Text;
            internal CanvasGroup Group;
            internal Tween Animation;
            internal int Device;
            internal Vector3 Position;
            internal float Rise;
        }

        private readonly List<IncomeLabel> incomeLabels = new(MaxIncomeLabels);
        private readonly Dictionary<int, long> pendingIncome = new();
        private readonly AudioSource[] cueVoices = new AudioSource[7];
        private readonly AudioClip[] cueClips = new AudioClip[7];
        private readonly float[] cueDistance = new float[7], nextCue = new float[7];
        private AudioClip menuMusic;
        private readonly AudioClip[] workshopMusic = new AudioClip[2];
        private bool musicInWorkshop;
        private int currentTrack;
        private float nextIncome;

        private void BuildIncomeFeedback()
        {
            incomeLabels.Clear();
            var layer = Full("Income feedback", hud, null);
            for (int i = 0; i < MaxIncomeLabels; i++)
            {
                var label = CenterText(layer, "", 28, Warm, Vector2.zero, new Vector2(240, 43));
                label.fontStyle = FontStyle.Bold;
                ShadowText(label, new Vector2(1, -2));
                var group = label.gameObject.AddComponent<CanvasGroup>();
                group.blocksRaycasts = false;
                label.gameObject.SetActive(false);
                incomeLabels.Add(new IncomeLabel { Text = label, Group = group });
            }
        }

        private void BuildWorkshopAudio()
        {
            menuMusic = Resources.Load<AudioClip>("WorkshopAudio/IceShore");
            workshopMusic[0] = Resources.Load<AudioClip>("WorkshopAudio/WorkshopDawn");
            workshopMusic[1] = Resources.Load<AudioClip>("WorkshopAudio/WorkshopNight");
            string[] names = { "Coin", "Arm", "Crush", "Generator", "Unlock", "Pick", "Drop" };
            for (int i = 0; i < names.Length; i++)
            {
                cueClips[i] = Resources.Load<AudioClip>("WorkshopAudio/" + names[i]);
                var voice = gameObject.AddComponent<AudioSource>();
                voice.playOnAwake = false;
                voice.clip = cueClips[i];
                voice.volume = WorkshopPreferences.EffectsVolume;
                cueVoices[i] = voice;
            }
            ClearProductionFeedback();
            room.ProductionReceived += ReceiveProduction;
        }

        private void SetEffectsVolume(float volume)
        {
            foreach (var voice in cueVoices)
                voice.volume = volume;
        }

        private void UpdateWorkshopMusic()
        {
            if (music == null)
                return;
            bool workshop = room.InWorkshop;
            if (workshop != musicInWorkshop)
            {
                musicInWorkshop = workshop;
                currentTrack = 0;
                music.clip = workshop ? workshopMusic[0] : menuMusic;
                music.loop = !workshop;
                music.Play();
            }
            else if (!music.isPlaying && music.clip != null)
            {
                if (workshop)
                {
                    currentTrack = (currentTrack + 1) % workshopMusic.Length;
                    music.clip = workshopMusic[currentTrack];
                }
                music.Play();
            }
        }

        private void ReceiveProduction(ProductionEntry[] entries)
        {
            if (world == null || !room.InWorkshop)
                return;
            foreach (var entry in entries)
            {
                if (entry.Cue == ProductionCue.Unlock)
                {
                    QueueCue((int)entry.Cue, 0);
                    continue;
                }
                if (!room.Layouts.TryGetValue(entry.Id, out var layout))
                    continue;
                if (entry.Amount > 0 && !paused && !ProgressOpen)
                    pendingIncome[entry.Id] = pendingIncome.GetValueOrDefault(entry.Id) + entry.Amount;
                float distance = (world.ViewCamera.transform.position - layout.Position).sqrMagnitude;
                if (distance < 26 * 26)
                    QueueCue((int)entry.Cue, distance);
            }
        }

        private void QueueCue(int cue, float squaredDistance)
        {
            if (cueClips[cue] != null && !cueVoices[cue].isPlaying && Time.unscaledTime >= nextCue[cue])
                cueDistance[cue] = Mathf.Min(cueDistance[cue], squaredDistance);
        }

        private void PlayCues()
        {
            for (int i = 0; i < cueDistance.Length; i++)
            {
                float distance = cueDistance[i];
                cueDistance[i] = float.PositiveInfinity;
                if (float.IsPositiveInfinity(distance) || cueVoices[i].isPlaying)
                    continue;
                float gain = Mathf.Lerp(1f, .22f, Mathf.Sqrt(distance) / 26f);
                cueVoices[i].volume = WorkshopPreferences.EffectsVolume * gain * (i == (int)ProductionCue.Generator ? .32f : .8f);
                cueVoices[i].Play();
                nextCue[i] = Time.unscaledTime + cueClips[i].length + (i == (int)ProductionCue.Generator ? .7f : .12f);
            }
        }

        private void UpdateProductionFeedback()
        {
            PlayCues();
            if (Time.unscaledTime >= nextIncome)
            {
                nextIncome = Time.unscaledTime + IncomeCadence;
                foreach (var income in pendingIncome)
                {
                    if (!room.Layouts.TryGetValue(income.Key, out var layout))
                        continue;
                    Vector3 position = layout.Position + Vector3.up * (layout.BodyHeight + .35f);
                    if (TryIncomePosition(position, out var point))
                        ShowIncome(income.Key, income.Value, position, point);
                }
                pendingIncome.Clear();
            }
            foreach (var label in incomeLabels)
            {
                if (label.Animation == null)
                    continue;
                bool visible = TryIncomePosition(label.Position, out var point);
                label.Text.enabled = visible;
                label.Text.rectTransform.anchoredPosition = point + Vector2.up * label.Rise;
            }
        }

        private bool TryIncomePosition(Vector3 position, out Vector2 point)
        {
            point = default;
            Vector3 projection = world.ViewCamera.WorldToViewportPoint(position);
            return projection.z > 0 && projection.x > 0 && projection.x < 1 && projection.y > 0 && projection.y < 1 &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(screen,
                    world.ViewCamera.ViewportToScreenPoint(projection), null, out point);
        }

        private void ShowIncome(int id, long amount, Vector3 position, Vector2 point)
        {
            IncomeLabel free = null;
            foreach (var candidate in incomeLabels)
            {
                if (candidate.Animation == null)
                    free ??= candidate;
                else if (candidate.Device == id)
                {
                    free = candidate;
                    break;
                }
            }
            if (free == null)
                return;
            free.Animation?.Kill();
            free.Device = id;
            free.Position = position;
            free.Rise = 0;
            free.Text.rectTransform.anchoredPosition = point;
            free.Text.text = $"¥+{amount:N0}";
            free.Text.enabled = true;
            free.Group.alpha = 1;
            free.Text.gameObject.SetActive(true);
            var sequence = DOTween.Sequence().SetLink(free.Text.gameObject).SetUpdate(true);
            sequence.Join(DOTween.To(() => free.Rise, value => free.Rise = value, 47, .72f).SetEase(Ease.OutQuad));
            sequence.Insert(.12f, free.Group.DOFade(0, .60f));
            sequence.OnKill(() =>
            {
                free.Animation = null;
                if (free.Text != null)
                    free.Text.gameObject.SetActive(false);
            });
            free.Animation = sequence;
        }

        private void ClearProductionFeedback()
        {
            foreach (var label in incomeLabels)
                label.Animation?.Kill();
            pendingIncome.Clear();
            for (int i = 0; i < cueDistance.Length; i++)
            {
                cueDistance[i] = float.PositiveInfinity;
                nextCue[i] = 0;
                if (cueVoices[i] != null)
                    cueVoices[i].Stop();
            }
        }
    }
}

