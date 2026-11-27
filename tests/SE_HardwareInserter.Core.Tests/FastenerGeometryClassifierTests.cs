using System;
using FluentAssertions;
using SE_HardwareInserter.Core.Geometry;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    /// <summary>
    /// Convención de los casos: el eje del tornillo es Z, el asiento bajo cabeza está en z=0 y el
    /// vástago se extiende hacia +z, salvo que el caso indique otra cosa.
    /// </summary>
    public class FastenerGeometryClassifierTests
    {
        private readonly FastenerGeometryClassifier _classifier = new FastenerGeometryClassifier();

        [Fact]
        public void Classify_ParejaUnicaCompatible_ResuelveIndicesYDiametro()
        {
            var result = _classifier.Classify(
                6.05,
                new[] { Shank(10, radius: 3, from: 0, to: 20) },
                new[] { Plane(20, PlusZ, z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Resolved);
            result.CylinderSourceIndex.Should().Be(10);
            result.PlaneSourceIndex.Should().Be(20);
            result.ShankDiameterMm.Should().BeApproximately(6.0, 1e-9);
        }

        [Fact]
        public void Classify_DosVastagosEquivalentes_DevuelveAmbiguous()
        {
            var result = _classifier.Classify(
                6.05,
                new[]
                {
                    Shank(1, radius: 3, from: 0, to: 20),
                    Shank(2, radius: 3, from: 0, to: 20, x: 50),
                },
                new[] { Plane(3, PlusZ, z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Ambiguous);
        }

        [Fact]
        public void Classify_CilindroDeCabezaMayorQueElAgujero_EligeElVastago()
        {
            var result = _classifier.Classify(
                6.05,
                new[]
                {
                    Shank(1, radius: 3, from: 0, to: 12),
                    Shank(2, radius: 5, from: -5, to: 0),
                },
                new[] { Plane(3, PlusZ, z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Resolved);
            result.CylinderSourceIndex.Should().Be(1);
        }

        [Fact]
        public void Classify_VastagoCortoConParejaUnica_SeMantieneCompatible()
        {
            var result = _classifier.Classify(
                6.0,
                new[] { Shank(1, radius: 3, from: 0, to: 1) },
                new[] { Plane(2, PlusZ, z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Resolved);
        }

        [Fact]
        public void Classify_PlanoAMitadDelVastago_DevuelveUnsupported()
        {
            var result = _classifier.Classify(
                6.0,
                new[] { Shank(1, radius: 3, from: 0, to: 10) },
                new[] { Plane(2, PlusZ, z: 5, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Unsupported);
        }

        [Fact]
        public void Classify_SinCilindros_DevuelveUnsupported()
        {
            var result = _classifier.Classify(
                6.0,
                Array.Empty<CylinderFaceDescriptor>(),
                new[] { Plane(1, PlusZ, z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Unsupported);
        }

        [Fact]
        public void Classify_SinPlanos_DevuelveUnsupported()
        {
            var result = _classifier.Classify(
                6.0,
                new[] { Shank(1, radius: 3, from: 0, to: 10) },
                Array.Empty<PlaneFaceDescriptor>());

            result.Status.Should().Be(FastenerGeometryStatus.Unsupported);
        }

        [Fact]
        public void Classify_DiametroMayorQueAgujeroMasTolerancia_DevuelveUnsupported()
        {
            var result = _classifier.Classify(
                6.0,
                new[] { Shank(1, radius: 3.026, from: 0, to: 10) },
                new[] { Plane(2, PlusZ, z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Unsupported);
        }

        [Fact]
        public void Classify_CilindroMuyInferiorAlAgujero_DevuelveUnsupported()
        {
            var result = _classifier.Classify(
                20.0,
                new[] { Shank(1, radius: 1, from: 0, to: 10) },
                new[] { Plane(2, PlusZ, z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Unsupported);
        }

        [Fact]
        public void Classify_NormalAUnAnguloMayorDeUnGrado_DevuelveUnsupported()
        {
            var angle = 2.0 * Math.PI / 180.0;
            var tiltedNormal = new GeometryVector3(Math.Sin(angle), 0, Math.Cos(angle));

            var result = _classifier.Classify(
                6.0,
                new[] { Shank(1, radius: 3, from: 0, to: 10) },
                new[] { Plane(2, tiltedNormal, z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Unsupported);
        }

        [Fact]
        public void Classify_ParedDeAgujero_NoEsVastago()
        {
            var result = _classifier.Classify(
                6.0,
                new[] { Shank(1, radius: 3, from: 0, to: 10, isOuter: false) },
                new[] { Plane(2, PlusZ, z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Unsupported);
        }

        [Fact]
        public void Classify_CilindroSinExtension_NoResuelveSinPosicionDemostrable()
        {
            var cylinder = new CylinderFaceDescriptor(
                1,
                radiusMm: 3,
                axis: new GeometryVector3(0, 0, 5),
                axisPoint: null,
                extentStartMm: null,
                extentEndMm: null,
                isOuter: true);

            var result = _classifier.Classify(
                6.0,
                new[] { cylinder },
                new[] { Plane(2, new GeometryVector3(0, 0, -2), z: 0, loops: 2) });

            result.Status.Should().Be(FastenerGeometryStatus.Ambiguous);
        }

        [Fact]
        public void Classify_PlanoSinPunto_DevuelveAmbiguous()
        {
            var plane = new PlaneFaceDescriptor(2, PlusZ, point: null, loopCount: 2);

            var result = _classifier.Classify(
                6.0,
                new[] { Shank(1, radius: 3, from: 0, to: 10) },
                new[] { plane });

            result.Status.Should().Be(FastenerGeometryStatus.Ambiguous);
        }

        /// <summary>
        /// M8x30 con cabeza de 5 mm. Solid Edge sitúa el punto base del cilindro en cualquier
        /// punto del eje y orienta el eje en cualquier sentido: el resultado no depende de ello.
        /// </summary>
        [Theory]
        [InlineData(30.0, 1.0)]
        [InlineData(0.0, 1.0)]
        [InlineData(-100.0, 1.0)]
        [InlineData(30.0, -1.0)]
        [InlineData(0.0, -1.0)]
        public void Classify_TornilloConCualquierPuntoBaseYSentido_EligeAsientoBajoCabeza(
            double axisPointZ,
            double axisSign)
        {
            var shank = Shank(1, radius: 4, from: 0, to: 30, axisPointZ: axisPointZ, axisSign: axisSign);
            var headTop = Plane(2, MinusZ, z: -5, loops: 1);
            var seat = Plane(3, PlusZ, z: 0, loops: 2);
            var tip = Plane(4, PlusZ, z: 30, loops: 1);

            var result = _classifier.Classify(9.0, new[] { shank }, new[] { headTop, seat, tip });

            result.Status.Should().Be(FastenerGeometryStatus.Resolved);
            result.CylinderSourceIndex.Should().Be(1);
            result.PlaneSourceIndex.Should().Be(3);
        }

        /// <summary>
        /// M16x100 ISO 4014: la rosca parte el vástago en dos caras cuyo punto base común está en
        /// la punta, y bajo la cabeza hay cara de arandela (c = 0,5) además de la base del hexágono.
        /// </summary>
        [Fact]
        public void Classify_VastagoPartidoPorLaRoscaConCaraDeArandela_EligeLaCaraDeArandela()
        {
            var threaded = Shank(1, radius: 8, from: -97.6, to: -62, axisPointZ: -100);
            var plain = Shank(2, radius: 8, from: -62, to: -0.5, axisPointZ: -100);
            var washerFace = Plane(3, MinusZ, z: -0.5, loops: 2);
            var hexagonBase = Plane(4, MinusZ, z: 0, loops: 2);
            var tip = Plane(5, MinusZ, z: -100, loops: 1);
            var headTop = Plane(6, PlusZ, z: 10, loops: 1);

            var result = _classifier.Classify(
                18.0,
                new[] { threaded, plain },
                new[] { headTop, tip, hexagonBase, washerFace });

            result.Status.Should().Be(FastenerGeometryStatus.Resolved);
            result.CylinderSourceIndex.Should().Be(2);
            result.PlaneSourceIndex.Should().Be(3);
            result.ShankDiameterMm.Should().BeApproximately(16.0, 1e-9);
        }

        [Fact]
        public void Classify_SoloLaPunta_DevuelveUnsupported()
        {
            var result = _classifier.Classify(
                9.0,
                new[] { Shank(1, radius: 4, from: 0, to: 30) },
                new[] { Plane(2, PlusZ, z: 30, loops: 1) });

            result.Status.Should().Be(FastenerGeometryStatus.Unsupported);
        }

        [Fact]
        public void Classify_CaraHaciaElVastagoSinContornoInterior_DevuelveUnsupported()
        {
            var result = _classifier.Classify(
                9.0,
                new[] { Shank(1, radius: 4, from: 0, to: 30) },
                new[] { Plane(2, PlusZ, z: 0, loops: 1) });

            result.Status.Should().Be(FastenerGeometryStatus.Unsupported);
        }

        [Fact]
        public void Classify_AsientoSinContornosConocidos_DevuelveAmbiguous()
        {
            var result = _classifier.Classify(
                9.0,
                new[] { Shank(1, radius: 4, from: 0, to: 30) },
                new[]
                {
                    Plane(2, PlusZ, z: 0, loops: null),
                    Plane(3, PlusZ, z: 30, loops: null),
                });

            result.Status.Should().Be(FastenerGeometryStatus.Ambiguous);
        }

        [Fact]
        public void Classify_AsientoEnLosDosExtremos_DevuelveAmbiguous()
        {
            var result = _classifier.Classify(
                9.0,
                new[] { Shank(1, radius: 4, from: 0, to: 30) },
                new[]
                {
                    Plane(2, PlusZ, z: 0, loops: 2),
                    Plane(3, MinusZ, z: 30, loops: 2),
                });

            result.Status.Should().Be(FastenerGeometryStatus.Ambiguous);
        }

        private static GeometryVector3 PlusZ => new GeometryVector3(0, 0, 1);

        private static GeometryVector3 MinusZ => new GeometryVector3(0, 0, -1);

        private static CylinderFaceDescriptor Shank(
            int index,
            double radius,
            double from,
            double to,
            double x = 0,
            double axisPointZ = 0,
            double axisSign = 1,
            bool? isOuter = true)
        {
            return new CylinderFaceDescriptor(
                index,
                radius,
                new GeometryVector3(0, 0, axisSign),
                new GeometryVector3(x, 0, axisPointZ),
                (from - axisPointZ) * axisSign,
                (to - axisPointZ) * axisSign,
                isOuter);
        }

        private static PlaneFaceDescriptor Plane(int index, GeometryVector3 normal, double z, int? loops)
        {
            return new PlaneFaceDescriptor(index, normal, new GeometryVector3(0, 0, z), loops);
        }
    }
}
