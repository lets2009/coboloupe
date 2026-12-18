       01  DETAIL-REC.
           05  D-KUBUN          PIC 9(1).
           05  D-KOKYAKU-CD     PIC X(10).
           05  D-KOKYAKU-NM     PIC N(20).
           05  D-KINGAKU        PIC S9(11) COMP-3.
           05  D-OCCURS-AREA.
               10  D-ITEM       PIC X(5) OCCURS 3 TIMES.
           05  D-FILLER         PIC X(28).
