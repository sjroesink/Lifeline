ALTER TABLE sources DROP CONSTRAINT sources_kind_check;
ALTER TABLE sources ADD CHECK(kind IN ('garmin','ha','weather','air','garmin-extra'));
