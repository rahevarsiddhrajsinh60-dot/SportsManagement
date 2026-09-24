-- Create the Database
CREATE DATABASE SportifyDB;
GO

USE SportifyDB;
GO

-- Create Teams Table
CREATE TABLE Teams (
    TeamId INT IDENTITY(1,1) PRIMARY KEY,
    TeamName NVARCHAR(100) NOT NULL,
    CoachName NVARCHAR(100)
);

-- Create Players Table
CREATE TABLE Players (
    PlayerId INT IDENTITY(1,1) PRIMARY KEY,
    FullName NVARCHAR(100) NOT NULL,
    Email NVARCHAR(100),
    TeamId INT FOREIGN KEY REFERENCES Teams(TeamId),
    MatchesPlayed INT DEFAULT 0,
    TotalRuns INT DEFAULT 0,
    TotalWickets INT DEFAULT 0
);

-- Insert Sample Data
INSERT INTO Teams (TeamName, CoachName) 
VALUES ('NCC Warriors', 'Ravi Kumar'), ('City College', 'Amit Singh');

INSERT INTO Players (FullName, TeamId, TotalRuns, TotalWickets) 
VALUES ('Arjun Sharma', 1, 72, 1), ('Rohit Verma', 2, 58, 2);