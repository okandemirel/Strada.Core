using NUnit.Framework;
using Strada.Core.Editor.Windows;
using UnityEngine;

namespace Strada.Core.Editor.Tests.Windows
{
    /// <summary>
    /// B7 (M05-01): the Entity Inspector wrote components back just by drawing them. Two
    /// of its field conversions changed a value nobody had touched: a uint went through
    /// Mathf.Max(float, float) and lost its low bits, and a Quaternion was re-derived from
    /// its Euler angles. The window now writes back only when a control reports a change;
    /// these are the conversions it applies when one does.
    /// </summary>
    [TestFixture]
    public class EntityInspectorFieldTests
    {
        [Test]
        public void ToUInt_KeepsEveryBit()
        {
            Assert.That(EntityInspectorOps.ToUInt(0x9E3779B9L), Is.EqualTo(0x9E3779B9u));
            Assert.That(EntityInspectorOps.ToUInt(uint.MaxValue), Is.EqualTo(uint.MaxValue));
            Assert.That(EntityInspectorOps.ToUInt(16777217L), Is.EqualTo(16777217u), "2^24 + 1 is the first int a float cannot hold");
        }

        [Test]
        public void ToUInt_ClampsOutOfRangeInput()
        {
            Assert.That(EntityInspectorOps.ToUInt(-5), Is.EqualTo(0u));
            Assert.That(EntityInspectorOps.ToUInt((long)uint.MaxValue + 10), Is.EqualTo(uint.MaxValue));
        }

        [Test]
        public void FromEulerEdit_LeavesAnUneditedQuaternionAlone()
        {
            var zero = default(Quaternion);
            var shown = zero.eulerAngles;
            var back = EntityInspectorOps.FromEulerEdit(zero, shown, shown);
            Assert.That(new Vector4(back.x, back.y, back.z, back.w), Is.EqualTo(Vector4.zero),
                "an untouched default (0,0,0,0) must not become identity");

            var q = new Quaternion(0.1f, 0.2f, 0.3f, 0.927362f);
            var shownQ = q.eulerAngles;
            var backQ = EntityInspectorOps.FromEulerEdit(q, shownQ, shownQ);
            Assert.That(backQ.x, Is.EqualTo(q.x));
            Assert.That(backQ.y, Is.EqualTo(q.y));
            Assert.That(backQ.z, Is.EqualTo(q.z));
            Assert.That(backQ.w, Is.EqualTo(q.w));
        }

        [Test]
        public void FromEulerEdit_AppliesAnEdit()
        {
            var q = Quaternion.identity;
            var back = EntityInspectorOps.FromEulerEdit(q, q.eulerAngles, new Vector3(0f, 90f, 0f));
            Assert.That(Quaternion.Angle(back, Quaternion.Euler(0f, 90f, 0f)), Is.LessThan(0.01f));
        }
    }
}
