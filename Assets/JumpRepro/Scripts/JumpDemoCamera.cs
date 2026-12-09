using UnityEngine;

namespace JumpDemo
{
    /// <summary>プレイヤーを横から追うカメラ（縦は固定）。</summary>
    public class JumpDemoCamera : MonoBehaviour
    {
        /// <summary>録画の縦横比(960x1080)。ラベルが画面の端で切れないかの判定に使う。</summary>
        public const float ViewAspect = 960f / 1080f;

        public Transform target;
        public float offsetX = -2.6f;   // キャラを画面の右寄りに置き、過去の軌跡が左に並んで残るようにする
        public float fixedY = 0.5f;

        void LateUpdate()
        {
            if (target == null) return;
            transform.position = new Vector3(target.position.x + offsetX, fixedY, transform.position.z);
        }
    }
}
