CREATE TABLE experiment_protocols (
    experiment_id uuid REFERENCES analysis_experiments ON DELETE CASCADE,
    version integer NOT NULL CHECK (version>0),
    created_at timestamptz NOT NULL DEFAULT now(),
    definition jsonb NOT NULL,
    phases jsonb NOT NULL,
    PRIMARY KEY (experiment_id,version)
);
CREATE VIEW legacy_experiment_protocols AS
SELECT id AS experiment_id,1 AS version,jsonb_build_object('name',name,'baselineStart',baseline_start,'changeStart',change_start,
  'endDay',end_day,'outcome','sleep','exposure','','schedule','','repeats',1,'washoutDays',0,'randomize',false,'reason','') AS definition,
  jsonb_build_array(jsonb_build_object('arm','A','start',baseline_start,'end',change_start-1),
                    jsonb_build_object('arm','B','start',change_start,'end',end_day)) AS phases
FROM analysis_experiments;
INSERT INTO experiment_protocols(experiment_id,version,definition,phases) SELECT * FROM legacy_experiment_protocols;
CREATE TABLE experiment_days (
    experiment_id uuid NOT NULL,version integer NOT NULL,day date NOT NULL,
    adherence text NOT NULL CHECK(adherence IN ('met','missed','unknown')),
    illness boolean NOT NULL, travel boolean NOT NULL, note text NOT NULL,
    revision integer NOT NULL DEFAULT 1,
    PRIMARY KEY(experiment_id,version,day),
    FOREIGN KEY(experiment_id,version) REFERENCES experiment_protocols ON DELETE CASCADE
);
CREATE TABLE erased_experiments(id uuid PRIMARY KEY);
