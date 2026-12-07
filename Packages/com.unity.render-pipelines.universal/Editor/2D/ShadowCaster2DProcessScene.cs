using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>
    /// Anterra fork: GameObject.isStatic is always false in a player, which made every static shadow caster dynamic in
    /// builds. This stores each caster's static flag in the scene while it is built (and when Play Mode loads it), so
    /// ShadowCaster2D can read it at runtime. Casters in prefabs instantiated at runtime are not covered.
    /// </summary>
    class ShadowCaster2DProcessScene : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var caster in root.GetComponentsInChildren<ShadowCaster2D>(true))
                    caster.m_StaticWhenBuilt = caster.gameObject.isStatic;
            }
        }
    }
}
