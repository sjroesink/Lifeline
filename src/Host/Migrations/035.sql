CREATE INDEX route_points_place ON route_points USING spgist (point(longitude, latitude))
    WHERE NOT mock AND accuracy_meters BETWEEN 0 AND 50;
