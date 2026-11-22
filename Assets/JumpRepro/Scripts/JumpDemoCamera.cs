using UnityEngine;

namespace JumpDemo
{
    /// <summary>プレイヤーを横から追うカメラ（縦は固定）。</summary>
    public class JumpDemoCamera : MonoBehaviour
    {
        public Transform target;
        public float offsetX = -2.6f;   // キャラを画面の右寄りに置き、過去の軌跡が左に並んで残るようにする
        public float fixedY = 2f;

        void LateUpdate()
        {
            if (target == null) return;
            transform.position = new Vector3(target.position.x + offsetX, fixedY, transform.position.z);
        }
    }
}
