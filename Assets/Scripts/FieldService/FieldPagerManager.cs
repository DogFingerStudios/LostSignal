using UnityEngine;

namespace KeepDriving
{
    [DisallowMultipleComponent]
    public sealed class FieldPagerManager : MonoBehaviour
    {
        public static FieldPagerManager Instance { get; private set; }
        internal FieldPager Pager { get; private set; }
        internal FieldPagerUI UI { get; private set; }

        private void Awake()
        {
            if (Instance && Instance != this)
            {
                Debug.LogWarning("Only one FieldPagerManager can be active.", this);
                enabled = false;
                return;
            }

            Pager = new FieldPager();
            UI = new FieldPagerUI(Pager);
            Instance = this;
        }

        private void Update()
        {
            Pager.Advance(Time.unscaledDeltaTime);
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }
    }
}
