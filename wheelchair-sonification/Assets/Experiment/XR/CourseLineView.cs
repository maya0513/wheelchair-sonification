using System;
using UnityEngine;
using UnityEngine.Rendering;
using WheelchairSonification.Core;
using WheelchairSonification.Runtime;

namespace WheelchairSonification.XR
{
    // Draws the course line on the floor in tracking space. The meshes are
    // parented to the tracking origin with identity local transform, so
    // their vertices are tracking coordinates exactly as measured. UI/Default
    // is the shader the controller pointer already uses, so it is known to
    // be present in the Android build; depth testing is switched on so the
    // panel and the chair occlude the line instead of it painting over them.
    public sealed class CourseLineView : IDisposable
    {
        readonly GameObject lineObject,
            startObject;
        readonly Mesh lineMesh = new Mesh { name = "Course line" },
            startMesh = new Mesh { name = "Course start" };
        readonly Material lineMaterial,
            startMaterial;
        CourseSetupRecord shownRecord;
        StudyTask shownTask = StudyTask.None;

        public bool Visible => lineObject.activeSelf;

        public CourseLineView(Transform trackingOrigin)
        {
            lineMaterial = MaterialFor(CourseLineGeometry.LineColor);
            startMaterial = MaterialFor(CourseLineGeometry.StartColor);
            lineObject = MeshObject("Course line", trackingOrigin, lineMesh, lineMaterial);
            startObject = MeshObject("Course start", trackingOrigin, startMesh, startMaterial);
        }

        static Material MaterialFor(Color color)
        {
            var material = new Material(Shader.Find("UI/Default")) { color = color };
            material.SetInt("_ZTest", (int)CompareFunction.LessEqual);
            material.renderQueue = (int)RenderQueue.Transparent;
            return material;
        }

        static GameObject MeshObject(
            string name,
            Transform parent,
            Mesh mesh,
            Material material
        )
        {
            var target = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            target.transform.SetParent(parent, false);
            target.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = target.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            target.SetActive(false);
            return target;
        }

        // Rebuilds only when the record or the task actually changes, so
        // calling this every frame is cheap.
        public void Show(CourseSetupRecord record, StudyTask task)
        {
            if (record == null || task == StudyTask.None)
            {
                Hide();
                return;
            }
            if (!ReferenceEquals(record, shownRecord) || task != shownTask)
            {
                Fill(lineMesh, CourseLineGeometry.LineMesh(record, task));
                Fill(startMesh, CourseLineGeometry.StartMesh(record, task));
                shownRecord = record;
                shownTask = task;
            }
            lineObject.SetActive(true);
            startObject.SetActive(true);
        }

        public void Hide()
        {
            lineObject.SetActive(false);
            startObject.SetActive(false);
        }

        static void Fill(Mesh mesh, (Vector3[] vertices, int[] triangles) data)
        {
            mesh.Clear();
            mesh.vertices = data.vertices;
            mesh.triangles = data.triangles;
            mesh.RecalculateBounds();
        }

        public void Dispose()
        {
            UnityEngine.Object.Destroy(lineObject);
            UnityEngine.Object.Destroy(startObject);
            UnityEngine.Object.Destroy(lineMesh);
            UnityEngine.Object.Destroy(startMesh);
            UnityEngine.Object.Destroy(lineMaterial);
            UnityEngine.Object.Destroy(startMaterial);
        }
    }
}
