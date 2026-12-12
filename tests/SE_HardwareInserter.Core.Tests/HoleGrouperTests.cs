using System.Linq;
using FluentAssertions;
using SE_HardwareInserter.Core.Geometry;
using Xunit;

namespace SE_HardwareInserter.Core.Tests
{
    public class HoleGrouperTests
    {
        [Theory]
        [InlineData(9.0, 8.0, true)]
        [InlineData(9.0, 9.05, true)]
        [InlineData(9.0, 9.06, false)]
        [InlineData(9.0, 7.2, true)]
        [InlineData(9.0, 7.1, false)]
        [InlineData(18.0, 16.0, true)]
        [InlineData(11.0, 10.0, true)]
        [InlineData(11.0, 8.0, false)]
        [InlineData(13.0, 12.0, true)]
        [InlineData(13.0, 10.0, false)]
        [InlineData(10.0, 8.0, true)]
        [InlineData(2.6, 2.0, true)]
        [InlineData(9.0, 0.0, false)]
        [InlineData(0.0, 8.0, false)]
        [InlineData(double.NaN, 8.0, false)]
        public void Fits_AplicaHolguraYRelacionMinima(double hole, double fastener, bool expected)
        {
            HoleFit.Fits(hole, fastener).Should().Be(expected);
        }

        [Fact]
        public void Group_AgujeroPasante_DevuelveUnAgujeroConSuExtension()
        {
            var holes = HoleGrouper.Group(new[] { Wall(1, radius: 4.5, from: 0, to: 15) });

            holes.Should().HaveCount(1);
            holes[0].DiameterMm.Should().BeApproximately(9.0, 1e-9);
            holes[0].Minimum.Should().BeApproximately(0, 1e-9);
            holes[0].Maximum.Should().BeApproximately(15, 1e-9);
            holes[0].WiderAtMinimum.Should().BeFalse();
            holes[0].WiderAtMaximum.Should().BeFalse();
            holes[0].FaceSourceIndices.Should().Equal(1);
        }

        [Fact]
        public void Group_Refrentado_ElAgujeroEsElTramoEstrechoYMarcaElLadoAncho()
        {
            var holes = HoleGrouper.Group(new[]
            {
                Wall(1, radius: 7.5, from: 6.4, to: 15),
                Wall(2, radius: 4.5, from: 0, to: 6.4),
            });

            holes.Should().HaveCount(1);
            holes[0].DiameterMm.Should().BeApproximately(9.0, 1e-9);
            holes[0].FaceSourceIndices.Should().Equal(2);
            (holes[0].Maximum - holes[0].Minimum).Should().BeApproximately(6.4, 1e-9);
            (holes[0].WiderAtMinimum ^ holes[0].WiderAtMaximum).Should().BeTrue();
        }

        [Fact]
        public void Group_RefrentadoSeparadoPorChaflan_SigueMarcandoElLadoAncho()
        {
            var holes = HoleGrouper.Group(new[]
            {
                Wall(1, radius: 4.5, from: 0, to: 6),
                Wall(2, radius: 7.5, from: 7, to: 15),
            });

            holes.Should().HaveCount(1);
            holes[0].WiderAtMaximum.Should().BeTrue();
            holes[0].WiderAtMinimum.Should().BeFalse();
        }

        [Fact]
        public void Group_ParedPartidaEnDosCaras_EsUnSoloAgujero()
        {
            var holes = HoleGrouper.Group(new[]
            {
                Wall(1, radius: 4.5, from: 0, to: 7),
                Wall(2, radius: 4.5, from: 7, to: 15),
            });

            holes.Should().HaveCount(1);
            holes[0].FaceSourceIndices.Should().BeEquivalentTo(new[] { 1, 2 });
            holes[0].Maximum.Should().BeApproximately(15, 1e-9);
        }

        [Fact]
        public void Group_DosAgujerosCoaxialesSeparados_SonAgujerosDistintos()
        {
            var holes = HoleGrouper.Group(new[]
            {
                Wall(1, radius: 4.5, from: 0, to: 10),
                Wall(2, radius: 4.5, from: 50, to: 60),
            });

            holes.Should().HaveCount(2);
        }

        [Fact]
        public void Group_EjesDistintos_SonAgujerosDistintos()
        {
            var holes = HoleGrouper.Group(new[]
            {
                Wall(1, radius: 4.5, from: 0, to: 15),
                Wall(2, radius: 4.5, from: 0, to: 15, x: 160),
                Wall(3, radius: 3.4, from: 3, to: 15, x: 80),
            });

            holes.Should().HaveCount(3);
            holes.Select(hole => hole.DiameterMm).Should().BeEquivalentTo(new[] { 9.0, 9.0, 6.8 });
        }

        [Fact]
        public void Group_CilindrosExterioresODesconocidos_NoSonAgujeros()
        {
            var holes = HoleGrouper.Group(new[]
            {
                Wall(1, radius: 4.5, from: 0, to: 15, isOuter: true),
                Wall(2, radius: 4.5, from: 0, to: 15, x: 40, isOuter: null),
                new CylinderFaceDescriptor(3, 4.5, new GeometryVector3(0, 0, 1), null, null, null, false),
            });

            holes.Should().BeEmpty();
        }

        [Fact]
        public void Group_EjeEnSentidoContrario_SeAgrupaIgual()
        {
            var reversed = new CylinderFaceDescriptor(
                2,
                4.5,
                new GeometryVector3(0, 0, -1),
                new GeometryVector3(0, 0, 15),
                0,
                8,
                false);

            var holes = HoleGrouper.Group(new[] { Wall(1, radius: 4.5, from: 0, to: 7), reversed });

            holes.Should().HaveCount(1);
            holes[0].Minimum.Should().BeApproximately(0, 1e-9);
            holes[0].Maximum.Should().BeApproximately(15, 1e-9);
        }

        [Theory]
        // Sin apoyo en ningún extremo no hay lado.
        [InlineData(false, false, false, false, 1.0, false, null)]
        // Un solo apoyo decide, mire a donde mire el observador y aunque se pida invertir.
        [InlineData(true, false, false, false, 1.0, false, HoleEnd.Minimum)]
        [InlineData(true, false, false, false, 1.0, true, HoleEnd.Minimum)]
        [InlineData(false, true, false, false, -1.0, true, HoleEnd.Maximum)]
        // Con dos apoyos manda el refrentado.
        [InlineData(true, true, true, false, 1.0, false, HoleEnd.Minimum)]
        [InlineData(true, true, false, true, -1.0, false, HoleEnd.Maximum)]
        // Sin refrentado, el lado que mira al observador.
        [InlineData(true, true, false, false, 1.0, false, HoleEnd.Maximum)]
        [InlineData(true, true, false, false, -1.0, false, HoleEnd.Minimum)]
        // Invertir cambia el lado cuando los dos son posibles.
        [InlineData(true, true, false, false, 1.0, true, HoleEnd.Minimum)]
        [InlineData(true, true, true, false, 1.0, true, HoleEnd.Maximum)]
        public void Choose_DecideElLadoDeEntrada(
            bool supportAtMinimum,
            bool supportAtMaximum,
            bool widerAtMinimum,
            bool widerAtMaximum,
            double axisTowardsViewer,
            bool flip,
            HoleEnd? expected)
        {
            HoleSideSelector.Choose(
                    supportAtMinimum,
                    supportAtMaximum,
                    widerAtMinimum,
                    widerAtMaximum,
                    axisTowardsViewer,
                    flip)
                .Should().Be(expected);
        }

        private static CylinderFaceDescriptor Wall(
            int index,
            double radius,
            double from,
            double to,
            double x = 0,
            bool? isOuter = false)
        {
            return new CylinderFaceDescriptor(
                index,
                radius,
                new GeometryVector3(0, 0, 1),
                new GeometryVector3(x, 0, 0),
                from,
                to,
                isOuter);
        }
    }
}
