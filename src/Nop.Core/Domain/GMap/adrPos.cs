using System;

namespace Nop.Core.Domain.GMap
{
    public class AdrPos : BaseEntity
    {
        //latitude, longitude, and altitude 
        public double Latitude {  get;set;}
        public double Longitude { get; set; }
       
        public double Altitude { get; set; }
        public double HorizontalAccuracy { get; set; }
        public double VerticalAccuracy { get; set; }
        public double Course { get; set; }
        public double Speed { get; set; }

        public string Name { get; set; }

        public double Distance(AdrPos pos)
        {
            var longitudeSpan = (Longitude - pos.Longitude) < 0 ? Longitude - pos.Longitude + 360 : Longitude - pos.Longitude;

           return Math.Sqrt((Latitude - pos.Latitude) * (Latitude - pos.Latitude) + (longitudeSpan) * (longitudeSpan));
        }
        //public GeoCoordinate Coordinate 
        //{
        //get
        //{
        //    return new GeoCoordinate()
        //    {
        //        Latitude = Latitude,
        //        Longitude = Longitude,
        //        Altitude = Altitude,
        //        Course = Course,
        //        Speed = Speed,
        //        HorizontalAccuracy = HorizontalAccuracy,
        //        VerticalAccuracy = VerticalAccuracy,
        //    };
        //}

        }

    }

