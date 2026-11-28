using UnityEngine;

namespace Tomorin
{
    public sealed class WorkshopStage : MonoBehaviour
    {
        public Camera ViewCamera;
        public Mesh StoneMesh;
        public Material Metal, Dark, Cream, Ore, Safety, Cyan, Ghost, WeatheredOre;
        public GameObject OriginalStone;
        [SerializeField] private GameObject[] avatars;

        internal GameObject LoadAvatar(byte slot, Transform parent)
        {
            if (avatars == null || slot >= avatars.Length || avatars[slot] == null)
                return null;
            return Instantiate(avatars[slot], parent, false);
        }

        public void ShowProgress(RoomStatus status) => OriginalStone.SetActive(status.Discovery != 0 && !status.TargetDestroyed);

        internal void FitQuarry(StonePile pile)
        {
            float width = pile.HalfWidth;
            float back = pile.Back;
            const float front = -19.5f;
            const float wallHeight = 30f;
            const float wallThickness = .5f;
            var floor = transform.Find("Workshop Floor");
            floor.localPosition = new Vector3(0, -.3f, (back - 20) / 2);
            floor.localScale = new Vector3(2 * width + 3, .6f, back + 22);
            var frontWall = transform.Find("Entrance Curb");
            var backWall = transform.Find("Mine Back Wall");
            var endSize = new Vector3(2 * width + wallThickness, wallHeight, wallThickness);
            frontWall.localPosition = new Vector3(0, wallHeight / 2, front);
            backWall.localPosition = new Vector3(0, wallHeight / 2, back);
            frontWall.localScale = endSize;
            backWall.localScale = endSize;
            foreach (Transform item in transform)
            {
                if (item.name != "Boundary")
                    continue;
                item.localPosition = new Vector3(Mathf.Sign(item.localPosition.x) * width, wallHeight / 2, (front + back) / 2);
                item.localScale = new Vector3(wallThickness, wallHeight, back - front - wallThickness);
            }
            ViewCamera.allowMSAA = true;
            ViewCamera.farClipPlane = Mathf.Max(back * 1.55f, pile.Layers * StonePile.Rise + back);
        }
    }
}
