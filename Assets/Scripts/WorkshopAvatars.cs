using UnityEngine;

namespace Tomorin
{
    public static class WorkshopAvatars
    {
        private static readonly string[] Names = { "Tomorin", "DeepClaude", "奶龙", "塔菲" };
        private static readonly float[] Heights = { 1.46f, 1.68f, 1.44f, 1.62f };
        private static readonly int Motion = Animator.StringToHash("Motion");
        private static readonly int CrouchMove = Animator.StringToHash("CrouchMove");

        public static string Name(byte slot) => Names[Mathf.Min(slot, Names.Length - 1)];
        public static float Height(byte slot) => Heights[Mathf.Min(slot, Heights.Length - 1)];

        internal static void Animate(Animator animator, PlayerMotion motion, float speed, float delta)
        {
            if (animator == null)
                return;
            animator.SetInteger(Motion, (int)motion);
            float crouchMove = motion == PlayerMotion.Crouch ? Mathf.Clamp01((speed - .2f) / 1.7f) : 0;
            animator.SetFloat(CrouchMove, crouchMove, .1f, delta);
        }
    }
}
