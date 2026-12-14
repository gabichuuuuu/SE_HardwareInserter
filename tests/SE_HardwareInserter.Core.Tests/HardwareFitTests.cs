using System.Collections.Generic;
using FluentAssertions;
using SE_HardwareInserter.Core.Geometry;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    public sealed class HardwareFitTests
    {
        [Theory]
        // Agujero de paso: solo tornillos de su métrica.
        [InlineData(FitTargetKind.ClearanceHole, 11.0, HardwareKind.Bolt, 10.0, true)]
        [InlineData(FitTargetKind.ClearanceHole, 11.0, HardwareKind.Ring, 10.0, false)]
        [InlineData(FitTargetKind.ClearanceHole, 11.0, HardwareKind.Unknown, 10.0, false)]
        [InlineData(FitTargetKind.ClearanceHole, 13.0, HardwareKind.Bolt, 10.0, false)]
        // Agujero roscado: el nominal de la rosca, no el de la broca.
        [InlineData(FitTargetKind.TappedHole, 10.0, HardwareKind.Bolt, 10.0, true)]
        [InlineData(FitTargetKind.TappedHole, 10.0, HardwareKind.Bolt, 8.0, false)]
        [InlineData(FitTargetKind.TappedHole, 10.0, HardwareKind.Ring, 10.0, false)]
        // Vástago: tuercas y arandelas de su métrica.
        [InlineData(FitTargetKind.Shaft, 10.0, HardwareKind.Ring, 10.0, true)]
        [InlineData(FitTargetKind.Shaft, 8.6, HardwareKind.Ring, 10.0, true)]
        [InlineData(FitTargetKind.Shaft, 10.0, HardwareKind.Ring, 12.0, false)]
        [InlineData(FitTargetKind.Shaft, 10.0, HardwareKind.Ring, 8.0, false)]
        [InlineData(FitTargetKind.Shaft, 10.0, HardwareKind.Bolt, 10.0, false)]
        public void Fits_ExigeTipoYDiametro(
            FitTargetKind target,
            double targetDiameter,
            HardwareKind kind,
            double nominal,
            bool expected)
        {
            HardwareFit.Fits(target, targetDiameter, kind, nominal).Should().Be(expected);
        }

        [Fact]
        public void Classify_TornilloConPropiedad_EsTornillo()
        {
            var shape = HardwareShapeClassifier.Classify(Bolt(head: 16, shank: 10), 10);

            shape.Kind.Should().Be(HardwareKind.Bolt);
            shape.NominalMm.Should().Be(10);
        }

        [Fact]
        public void Classify_TornilloSinPropiedad_TomaElVastagoComoNominal()
        {
            var shape = HardwareShapeClassifier.Classify(Bolt(head: 16, shank: 10), null);

            shape.Kind.Should().Be(HardwareKind.Bolt);
            shape.NominalMm.Should().BeApproximately(10, 1e-9);
        }

        [Fact]
        public void Classify_Arandela_EsAnillo()
        {
            var faces = new[]
            {
                Cylinder(1, diameter: 20, from: 0, to: 2, outer: true),
                Cylinder(2, diameter: 10.5, from: 0, to: 2, outer: false),
            };

            HardwareShapeClassifier.Classify(faces, 10).Kind.Should().Be(HardwareKind.Ring);
            HardwareShapeClassifier.Classify(faces, null).NominalMm.Should().BeApproximately(10.5, 1e-9);
        }

        [Fact]
        public void Classify_TuercaRoscada_UsaElNominalDeLaRosca()
        {
            var faces = new[] { Cylinder(1, diameter: 10.25, from: 0, to: 10, outer: false, thread: 12) };

            HardwareShapeClassifier.Classify(faces, 12).Kind.Should().Be(HardwareKind.Ring);
            HardwareShapeClassifier.Classify(faces, null).NominalMm.Should().Be(12);
        }

        [Fact]
        public void Classify_HuecoDeCabezaQueNoAtraviesa_NoEsTaladro()
        {
            var faces = new List<CylinderFaceDescriptor>(Bolt(head: 16, shank: 10))
            {
                Cylinder(3, diameter: 8, from: 4, to: 10, outer: false),
            };

            HardwareShapeClassifier.Classify(faces, 10).Kind.Should().Be(HardwareKind.Bolt);
        }

        [Fact]
        public void Classify_ArandelaConChaflanEnElTaladro_EsAnillo()
        {
            var faces = new[]
            {
                Cylinder(1, diameter: 20, from: 0, to: 2, outer: true),
                Cylinder(2, diameter: 10.5, from: 0.5, to: 2, outer: false),
            };

            HardwareShapeClassifier.Classify(faces, 10).Kind.Should().Be(HardwareKind.Ring);
            HardwareShapeClassifier.Classify(faces, null).Kind.Should().Be(HardwareKind.Ring);
        }

        [Fact]
        public void Classify_TornilloConPuntaReducida_SigueSiendoTornilloDeSuMedida()
        {
            var faces = new[]
            {
                Cylinder(1, diameter: 16, from: 0, to: 6.4, outer: true),
                Cylinder(2, diameter: 10, from: -26, to: 0, outer: true),
                Cylinder(3, diameter: 7, from: -30, to: -26, outer: true),
            };

            HardwareShapeClassifier.Classify(faces, 10).Kind.Should().Be(HardwareKind.Bolt);
            HardwareShapeClassifier.Classify(faces, null).NominalMm.Should().BeApproximately(10, 1e-9);
        }

        [Fact]
        public void Classify_SinCilindros_EsDesconocido()
        {
            HardwareShapeClassifier.Classify(new CylinderFaceDescriptor[0], 10).Kind.Should().Be(HardwareKind.Unknown);
        }

        [Fact]
        public void Classify_NominalQueNoCorrespondeANingunaCara_EsDesconocido()
        {
            HardwareShapeClassifier.Classify(Bolt(head: 16, shank: 10), 20).Kind.Should().Be(HardwareKind.Unknown);
        }

        // Cabeza sobre z 0..6,4 y vástago bajo z 0, como las piezas de la validación.
        private static CylinderFaceDescriptor[] Bolt(double head, double shank) => new[]
        {
            Cylinder(1, diameter: head, from: 0, to: 6.4, outer: true),
            Cylinder(2, diameter: shank, from: -30, to: 0, outer: true),
        };

        private static CylinderFaceDescriptor Cylinder(
            int index,
            double diameter,
            double from,
            double to,
            bool outer,
            double? thread = null) =>
            new CylinderFaceDescriptor(
                index,
                diameter / 2.0,
                new GeometryVector3(0, 0, 1),
                new GeometryVector3(0, 0, 0),
                from,
                to,
                outer,
                thread);
    }
}
